using System;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;
using VNEXTInternshipCRM.Plugins.Helpers;
using VNEXTInternshipCRM.Plugins.Services;

namespace VNEXTInternshipCRM.Plugins.CustomApis
{
    /// <summary>
    /// EXT13 — vn_ManageDealApproval (Opportunity-bound Action, Main Operation PluginType).
    /// Operations: Submit, RecordDecision, Cancel (§7.4, BR20–BR22, R-01, R-02).
    /// </summary>
    public class ManageDealApproval : PluginBase
    {
        protected override void Execute(
            IPluginExecutionContext context,
            IOrganizationService service,
            IOrganizationServiceFactory factory,
            ITracingService trace,
            string correlationId)
        {
            RequireSynchronousTransaction(context);

            var target    = GetInput<EntityReference>(context, "Target");
            var operation = GetStringInput(context, "Operation");

            trace.Trace($"[EXT13] Operation={operation} Opportunity={target.Id} Initiating={context.InitiatingUserId}");

            switch (operation)
            {
                case "Submit":
                    HandleSubmit(context, service, factory, trace, target, correlationId);
                    break;
                case "RecordDecision":
                    HandleRecordDecision(context, service, factory, trace, target, correlationId);
                    break;
                case "Cancel":
                    HandleCancel(context, service, factory, trace, target, correlationId);
                    break;
                default:
                    throw new InvalidPluginExecutionException(
                        Err.CRM013 + $" (Unsupported approval operation '{operation}'. Allowed: Submit, RecordDecision, Cancel)");
            }
        }

        private static void HandleSubmit(
            IPluginExecutionContext context,
            IOrganizationService callerService,
            IOrganizationServiceFactory factory,
            ITracingService trace,
            EntityReference target,
            string correlationId)
        {
            var suppliedRequestId = GetOptionalGuidInput(context, "RequestId", Err.CRM013);
            if (suppliedRequestId.HasValue)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (RequestId must be absent on Submit)");

            var rowVersion = GetStringInput(context, "ExpectedRowVersion", required: false);
            if (string.IsNullOrWhiteSpace(NormalizeRowVersion(rowVersion)))
                throw new InvalidPluginExecutionException(Err.CRM021 + " (ExpectedRowVersion is required on Submit)");

            var writerSvc = InternalWriterService.RequireConfiguredWriter(callerService, factory, trace);

            if (SecurityService.IsConfiguredWorker(writerSvc, context.InitiatingUserId))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Automation Worker cannot submit commercial approval requests)");

            if (!SecurityService.HasRecordAccess(writerSvc, context.InitiatingUserId, target, AccessRights.WriteAccess))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Caller lacks Write access on the target Opportunity)");

            var opp = callerService.Retrieve(E.Opportunity, target.Id, new ColumnSet(
                E.Opp_Name, E.StateCode, E.Opp_Stage, E.Opp_Total, E.Opp_MaxDiscount,
                E.Opp_CurrentApproval, E.OwnerId, E.OwningBusinessUnit, E.TransactionCurrencyId));

            if (opp.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM006 + " (Opportunity is closed)");

            var stage = opp.GetAttributeValue<OptionSetValue>(E.Opp_Stage)?.Value ?? SC.Stage_Qualify;
            if (stage != SC.Stage_Propose && stage != SC.Stage_Close)
                throw new InvalidPluginExecutionException(
                    Err.CRM007 + " (Approval can only be submitted when Opportunity is in Propose or Close stage)");

            var oppCurrency = opp.GetAttributeValue<EntityReference>(E.TransactionCurrencyId);
            ValidationService.ValidateBaseCurrency(callerService, oppCurrency, Err.CRM009);

            if (!ValidationService.IsApprovalRequired(callerService, opp))
                throw new InvalidPluginExecutionException(Err.CRM022);

            var existingApprovalRef = opp.GetAttributeValue<EntityReference>(E.Opp_CurrentApproval);
            if (existingApprovalRef != null)
            {
                var existingAr = writerSvc.Retrieve(E.ApprovalRequest, existingApprovalRef.Id, new ColumnSet(E.AR_Result));
                var existingResult = existingAr.GetAttributeValue<OptionSetValue>(E.AR_Result)?.Value;

                if (existingResult == SC.AR_Pending)
                    throw new InvalidPluginExecutionException(
                        Err.CRM013 + " (A Pending approval request already exists for this Opportunity)");
                if (existingResult == SC.AR_Approved)
                    throw new InvalidPluginExecutionException(
                        Err.CRM013 + " (Current approval request is already Approved)");
                if (existingResult == SC.AR_Rejected)
                    throw new InvalidPluginExecutionException(
                        Err.CRM013 + " (Rejected request cannot be resubmitted unchanged; perform an actual EXT12 Line Add or Remove first)");

                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Opportunity already points to an active approval request)");
            }

            var dealOwnerRef = opp.GetAttributeValue<EntityReference>(E.OwnerId);
            if (dealOwnerRef == null || dealOwnerRef.Id == Guid.Empty)
                throw new InvalidPluginExecutionException(Err.CRM013 + " (Opportunity has no valid owner)");

            var oppBuRef = opp.GetAttributeValue<EntityReference>(E.OwningBusinessUnit);
            var approverRef = SecurityService.ResolveAndValidateNativeManager(
                writerSvc, dealOwnerRef.Id, oppBuRef?.Id, target.Id);

            // Parent RowVersion conditional compare-and-bump BEFORE creating Request/pointer (§6.3, §7.4)
            ConcurrencyService.CompareAndBump(callerService, target, rowVersion, trace);

            var oppName     = opp.GetAttributeValue<string>(E.Opp_Name) ?? "Opportunity";
            var oppTotal    = opp.GetAttributeValue<Money>(E.Opp_Total)?.Value ?? 0m;
            var oppMaxDisc  = opp.GetAttributeValue<decimal>(E.Opp_MaxDiscount);
            var requestId   = Guid.NewGuid();
            var shortPrefix = oppName.Length > 40 ? oppName.Substring(0, 40) : oppName;
            var shortName   = $"APR-{shortPrefix}-{requestId.ToString("N").Substring(0, 6).ToUpperInvariant()}";

            var requestEntity = new Entity(E.ApprovalRequest)
            {
                Id = requestId,
                [E.AR_Name]        = shortName,
                [E.AR_Opportunity] = target,
                [E.OwnerId]        = dealOwnerRef,
                [E.AR_DealOwner]   = dealOwnerRef,
                [E.AR_Approver]    = approverRef,
                [E.AR_Total]       = new Money(oppTotal),
                [E.AR_MaxDiscount] = oppMaxDisc,
                [E.AR_SubmittedOn] = DateTime.UtcNow,
                [E.AR_Result]      = new OptionSetValue(SC.AR_Pending)
            };
            if (oppCurrency != null)
                requestEntity[E.TransactionCurrencyId] = oppCurrency;

            writerSvc.Create(requestEntity);

            writerSvc.Update(new Entity(E.Opportunity, target.Id)
            {
                [E.Opp_CurrentApproval] = new EntityReference(E.ApprovalRequest, requestId)
            });

            trace.Trace($"[EXT13] Submitted ApprovalRequest={requestId} Approver={approverRef.Id}");

            SetResponse(context, requestId, SC.AR_Pending, true, "Approval request submitted.", correlationId);
        }

        private static void HandleRecordDecision(
            IPluginExecutionContext context,
            IOrganizationService callerService,
            IOrganizationServiceFactory factory,
            ITracingService trace,
            EntityReference target,
            string correlationId)
        {
            var requestId = GetRequiredGuidInput(context, "RequestId", Err.CRM013);
            var outcome   = GetStringInput(context, "Outcome", required: false);
            var entraRaw  = GetStringInput(context, "ResponderEntraId", required: false);
            var comments  = GetStringInput(context, "Comments", required: false);

            if (outcome != "Approve" && outcome != "Reject")
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Outcome must be exact 'Approve' or 'Reject')");

            Guid responderEntraId;
            if (!Guid.TryParse(entraRaw, out responderEntraId) || responderEntraId == Guid.Empty)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Valid ResponderEntraId GUID is required for RecordDecision)");

            if (outcome == "Reject" && string.IsNullOrWhiteSpace(comments))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Nonblank comments are required when rejecting an approval request)");

            var writerSvc = InternalWriterService.RequireConfiguredWriter(callerService, factory, trace);

            // Strictly authenticate configured Automation Worker (§6.1, §7.4)
            var workerId = SecurityService.RequireAutomationWorkerId(writerSvc);
            if (context.InitiatingUserId != workerId)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (RecordDecision may only be invoked by the authorized Automation Worker)");

            var opp = writerSvc.Retrieve(E.Opportunity, target.Id, new ColumnSet(
                E.StateCode, E.Opp_Stage, E.Opp_Total, E.Opp_MaxDiscount,
                E.Opp_CurrentApproval, E.OwnerId, E.OwningBusinessUnit));

            if (opp.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM006 + " (Opportunity is closed)");

            var stage = opp.GetAttributeValue<OptionSetValue>(E.Opp_Stage)?.Value ?? SC.Stage_Qualify;
            if (stage != SC.Stage_Propose && stage != SC.Stage_Close)
                throw new InvalidPluginExecutionException(
                    Err.CRM007 + " (Opportunity must remain in Propose or Close stage)");

            if (!ValidationService.IsApprovalRequired(writerSvc, opp))
                throw new InvalidPluginExecutionException(Err.CRM022);

            var currentApprovalRef = opp.GetAttributeValue<EntityReference>(E.Opp_CurrentApproval);
            if (currentApprovalRef == null || currentApprovalRef.Id != requestId)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (RequestId does not match the Opportunity's current Pending request)");

            var ar = writerSvc.Retrieve(E.ApprovalRequest, requestId, new ColumnSet(
                E.AR_Opportunity, E.AR_Result, E.AR_DealOwner, E.AR_Approver,
                E.AR_Total, E.AR_MaxDiscount));

            var arOppRef   = ar.GetAttributeValue<EntityReference>(E.AR_Opportunity);
            var arResult   = ar.GetAttributeValue<OptionSetValue>(E.AR_Result)?.Value;
            var arOwner    = ar.GetAttributeValue<EntityReference>(E.AR_DealOwner);
            var arApprover = ar.GetAttributeValue<EntityReference>(E.AR_Approver);
            var arTotal    = ar.GetAttributeValue<Money>(E.AR_Total)?.Value ?? -1m;
            var arMaxDisc  = ar.GetAttributeValue<decimal>(E.AR_MaxDiscount);

            if (arOppRef == null || arOppRef.Id != target.Id)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Approval request does not belong to this Opportunity)");

            if (arResult != SC.AR_Pending)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Only a current Pending approval request can record a decision)");

            var oppOwner   = opp.GetAttributeValue<EntityReference>(E.OwnerId);
            var oppBu      = opp.GetAttributeValue<EntityReference>(E.OwningBusinessUnit);
            var oppTotal   = opp.GetAttributeValue<Money>(E.Opp_Total)?.Value ?? 0m;
            var oppMaxDisc = opp.GetAttributeValue<decimal>(E.Opp_MaxDiscount);

            if (arOwner == null || oppOwner == null || arOwner.Id != oppOwner.Id ||
                arTotal != oppTotal || arMaxDisc != oppMaxDisc)
            {
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Approval request snapshots no longer match the current Opportunity)");
            }

            if (arApprover == null || arApprover.Id == Guid.Empty)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Approval request is missing its resolved Manager snapshot)");

            // Verify actual responding Manager against immutable snapshot, Entra ID, role, and BU
            var verifiedResponder = SecurityService.ValidateApprovedResponderAndManager(
                writerSvc, oppOwner.Id, oppBu?.Id, target.Id, arApprover.Id, responderEntraId);

            // Worker RecordDecision gets a fresh RowVersion server-side for the parent latch (§7.4)
            ConcurrencyService.CompareAndBump(writerSvc, target, opp.RowVersion, trace);

            var newResult = outcome == "Approve" ? SC.AR_Approved : SC.AR_Rejected;
            var arUpdate = new Entity(E.ApprovalRequest, requestId)
            {
                [E.AR_Result]      = new OptionSetValue(newResult),
                [E.AR_Responder]   = verifiedResponder,
                [E.AR_RespondedOn] = DateTime.UtcNow
            };
            if (!string.IsNullOrWhiteSpace(comments))
                arUpdate[E.AR_ResponseComments] = comments.Trim();

            writerSvc.Update(arUpdate);

            trace.Trace($"[EXT13] Recorded decision {outcome} ({newResult}) for Request={requestId} Responder={verifiedResponder.Id}");

            var msg = outcome == "Approve"
                ? "Approval request approved."
                : "Approval request rejected (pointer retained until a Line Add/Remove clears it).";
            SetResponse(context, requestId, newResult, true, msg, correlationId);
        }

        private static void HandleCancel(
            IPluginExecutionContext context,
            IOrganizationService callerService,
            IOrganizationServiceFactory factory,
            ITracingService trace,
            EntityReference target,
            string correlationId)
        {
            var requestId  = GetRequiredGuidInput(context, "RequestId", Err.CRM013);
            var rowVersion = GetStringInput(context, "ExpectedRowVersion", required: false);
            if (string.IsNullOrWhiteSpace(NormalizeRowVersion(rowVersion)))
                throw new InvalidPluginExecutionException(Err.CRM021 + " (ExpectedRowVersion is required on Cancel)");

            var writerSvc = InternalWriterService.RequireConfiguredWriter(callerService, factory, trace);

            if (SecurityService.IsConfiguredWorker(writerSvc, context.InitiatingUserId))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Automation Worker cannot cancel approval requests)");

            if (!SecurityService.UserHasAnyRole(writerSvc, context.InitiatingUserId, SecurityService.SalesAdminRoleNames))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Only a Sales Administrator may cancel a Pending approval request)");

            var opp = callerService.Retrieve(E.Opportunity, target.Id, new ColumnSet(
                E.StateCode, E.Opp_CurrentApproval));

            if (opp.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM006 + " (Opportunity is closed)");

            var currentApprovalRef = opp.GetAttributeValue<EntityReference>(E.Opp_CurrentApproval);
            if (currentApprovalRef == null || currentApprovalRef.Id != requestId)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (RequestId does not match the Opportunity's current Pending request)");

            var ar = callerService.Retrieve(E.ApprovalRequest, requestId, new ColumnSet(
                E.AR_Opportunity, E.AR_Result));

            var arOppRef = ar.GetAttributeValue<EntityReference>(E.AR_Opportunity);
            var arResult = ar.GetAttributeValue<OptionSetValue>(E.AR_Result)?.Value;

            if (arOppRef == null || arOppRef.Id != target.Id)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Approval request does not belong to this Opportunity)");

            if (arResult != SC.AR_Pending)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Only a current Pending approval request can be Cancelled)");

            // Parent RowVersion conditional compare-and-bump before mutating Request/pointer
            ConcurrencyService.CompareAndBump(callerService, target, rowVersion, trace);

            writerSvc.Update(new Entity(E.ApprovalRequest, requestId)
            {
                [E.AR_Result] = new OptionSetValue(SC.AR_Cancelled)
            });

            writerSvc.Update(new Entity(E.Opportunity, target.Id)
            {
                [E.Opp_CurrentApproval] = null
            });

            trace.Trace($"[EXT13] Cancelled Pending Request={requestId}");

            SetResponse(context, requestId, SC.AR_Cancelled, true, "Pending approval request cancelled.", correlationId);
        }

        private static void SetResponse(
            IPluginExecutionContext context,
            Guid requestId,
            int result,
            bool accepted,
            string reason,
            string correlationId)
        {
            SetOutput(context, "RequestId",     requestId);
            SetOutput(context, "Result",        result);
            SetOutput(context, "Accepted",      accepted);
            SetOutput(context, "Reason",        reason);
            SetOutput(context, "CorrelationId", correlationId);
        }
    }
}
