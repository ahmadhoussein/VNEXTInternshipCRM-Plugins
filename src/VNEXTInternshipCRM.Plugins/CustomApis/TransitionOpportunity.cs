using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;
using VNEXTInternshipCRM.Plugins.Helpers;
using VNEXTInternshipCRM.Plugins.Services;

namespace VNEXTInternshipCRM.Plugins.CustomApis
{
    /// <summary>
    /// EXT11 — vn_TransitionOpportunity (Opportunity-bound Action, Main Operation PluginType).
    /// Commands: Advance, Won, Lost (§7.2).
    /// </summary>
    public class TransitionOpportunity : PluginBase
    {
        protected override void Execute(
            IPluginExecutionContext context,
            IOrganizationService service,
            IOrganizationServiceFactory factory,
            ITracingService trace,
            string correlationId)
        {
            RequireSynchronousTransaction(context);

            var target     = GetInput<EntityReference>(context, "Target");
            var command    = GetStringInput(context, "Command");
            var rowVersion = GetStringInput(context, "ExpectedRowVersion");

            trace.Trace($"[EXT11] Command={command} Opportunity={target.Id}");

            if (command != "Advance" && command != "Won" && command != "Lost")
                throw new InvalidPluginExecutionException(
                    $"CRM006: Invalid command '{command}'. Must be Advance, Won, or Lost.");

            // ── Concurrency: first parent-coordinated latch (§6.3, EXT02) ──
            var finalSeq = ConcurrencyService.CompareAndBump(service, target, rowVersion, trace);

            // ── Retrieve full Opportunity ────────────────────────────
            var opp = service.Retrieve(E.Opportunity, target.Id, new ColumnSet(
                E.Opp_Stage, E.Opp_Probability, E.Opp_Total, E.Opp_MaxDiscount,
                E.Opp_Need, E.Opp_DecisionMaker, E.Opp_NextStep, E.Opp_ProposalSummary,
                E.Opp_ExpectedClose, E.Opp_Account, E.Opp_PrimaryContact, E.Opp_CurrentApproval,
                E.Opp_CommandSequence, E.OwnerId, E.OwningBusinessUnit, E.StateCode, E.StatusCode,
                E.CreatedOn, E.TransactionCurrencyId));

            var stateCode    = opp.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value;
            var currentStage = opp.GetAttributeValue<OptionSetValue>(E.Opp_Stage)?.Value ?? SC.Stage_Qualify;

            if (stateCode != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM006 + " (Opportunity is already closed)");

            ValidationService.ValidateBaseCurrency(
                service, opp.GetAttributeValue<EntityReference>(E.TransactionCurrencyId), Err.CRM009);

            var now = DateTime.UtcNow;
            int newStage = currentStage;
            int newStatusCode;
            int newProbability;

            switch (command)
            {
                case "Advance":
                {
                    var targetStageRaw = GetInput<int>(context, "TargetStage", required: false);
                    var targetStage    = targetStageRaw == 0 ? currentStage + 1 : targetStageRaw;

                    ValidationService.ValidateStageReadiness(service, opp, currentStage, targetStage);

                    newStage       = targetStage;
                    newProbability = SC.ProbabilityFor(targetStage);
                    newStatusCode  = SC.Opp_Open;

                    service.Update(new Entity(E.Opportunity, target.Id)
                    {
                        [E.Opp_Stage]          = new OptionSetValue(newStage),
                        [E.Opp_Probability]    = newProbability,
                        [E.Opp_StageEnteredOn] = now,
                        [E.Opp_LastProgressOn] = now
                    });

                    // Mirror active BPF stage in same transaction (§6.2 F-02, §6.3)
                    var writerSvc = InternalWriterService.TryGetConfiguredWriter(service, factory, trace);
                    BpfService.MirrorOpportunityStage(service, writerSvc, target.Id, newStage, trace);
                    break;
                }

                case "Won":
                {
                    var comments     = GetStringInput(context, "Comments");
                    var closeDateRaw = GetInput<DateTime>(context, "ActualCloseDate");
                    var closeDate    = closeDateRaw.Date;

                    var writerSvc = InternalWriterService.TryGetConfiguredWriter(service, factory, trace);
                    ValidationService.ValidateWonClosure(service, opp, comments, closeDate, writerSvc);

                    var total = opp.GetAttributeValue<Money>(E.Opp_Total)?.Value ?? 0m;
                    newStatusCode = SC.Opp_Won;

                    service.Update(new Entity(E.Opportunity, target.Id)
                    {
                        [E.StateCode]           = new OptionSetValue(SC.Inactive),
                        [E.StatusCode]          = new OptionSetValue(SC.Opp_Won),
                        [E.Opp_Probability]     = 100,
                        [E.Opp_ClosedAmount]    = new Money(total),
                        [E.Opp_ActualCloseDate] = closeDate,
                        [E.Opp_CloseComments]   = comments.Trim(),
                        [E.Opp_LastProgressOn]  = now
                    });
                    break;
                }

                case "Lost":
                {
                    var comments     = GetStringInput(context, "Comments");
                    var closeDateRaw = GetInput<DateTime>(context, "ActualCloseDate");
                    var closeDate    = closeDateRaw.Date;
                    var lossReason   = GetInput<int>(context, "LossReason");

                    ValidationService.ValidateLostClosure(opp, comments, lossReason, closeDate);

                    newStatusCode = SC.Opp_Lost;

                    service.Update(new Entity(E.Opportunity, target.Id)
                    {
                        [E.StateCode]           = new OptionSetValue(SC.Inactive),
                        [E.StatusCode]          = new OptionSetValue(SC.Opp_Lost),
                        [E.Opp_Probability]     = 0,
                        [E.Opp_ClosedAmount]    = new Money(0m),
                        [E.Opp_ActualCloseDate] = closeDate,
                        [E.Opp_CloseComments]   = comments.Trim(),
                        [E.Opp_LossReason]      = new OptionSetValue(lossReason),
                        [E.Opp_LastProgressOn]  = now
                    });
                    break;
                }

                default:
                    throw new InvalidPluginExecutionException($"Unknown command: {command}");
            }

            SetOutput(context, "Stage",           newStage);
            SetOutput(context, "StatusReason",    newStatusCode);
            SetOutput(context, "CommandSequence", finalSeq);
            SetOutput(context, "CorrelationId",   correlationId);
        }
    }
}
