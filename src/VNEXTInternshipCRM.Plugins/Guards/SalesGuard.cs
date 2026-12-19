using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;
using VNEXTInternshipCRM.Plugins.Helpers;
using VNEXTInternshipCRM.Plugins.Services;

namespace VNEXTInternshipCRM.Plugins.Guards
{
    /// <summary>
    /// PL02 — SalesGuard
    /// Protects all core business tables from unauthorized direct writes,
    /// enforces BR01/BR02/BR07/BR10/BR12/BR15/BR18/BR21/BR24/BR25, and
    /// verifies trusted Custom API origin (EXT03).
    ///
    /// Register Pre-Validation, Synchronous on:
    /// - vn_lead: Create, Update, Delete, SetState
    /// - vn_opportunity: Create, Update, Delete, Assign, SetState
    /// - vn_opportunityline: Create, Update, Delete, Assign
    /// - vn_approvalrequest: Create, Update, Delete, Assign, SetState
    /// </summary>
    public class SalesGuard : PluginBase
    {
        private static readonly string[] TrustedOpportunityMutatingApis =
        {
            E.Api_TransitionOpportunity,
            E.Api_EditOpportunityLine,
            E.Api_ManageDealApproval
        };

        private static readonly string[] ProtectedOppFields =
        {
            E.Opp_Stage, E.Opp_Probability, E.Opp_Total, E.Opp_MaxDiscount,
            E.Opp_CurrentApproval, E.Opp_LastProgressOn, E.Opp_StageEnteredOn,
            E.Opp_ActualCloseDate, E.Opp_ClosedAmount, E.Opp_CloseComments,
            E.Opp_LossReason, E.Opp_CommandSequence, E.OwnerId,
            E.Opp_Account, E.Opp_PrimaryContact, E.Opp_OriginatingLead,
            "vn_account", "vn_primarycontact", "vn_dealowner",
            E.StatusCode, E.StateCode, E.TransactionCurrencyId
        };

        private static readonly string[] ProtectedLeadResultFields =
        {
            E.Lead_Account, E.Lead_Contact, E.Lead_Opportunity, E.Lead_QualifiedOn
        };

        protected override void Execute(
            IPluginExecutionContext context,
            IOrganizationService service,
            IOrganizationServiceFactory factory,
            ITracingService trace,
            string correlationId)
        {
            var entity  = context.PrimaryEntityName;
            var message = context.MessageName;

            trace.Trace($"[PL02] Entity={entity} Message={message}");

            if (message == "CreateMultiple" || message == "UpdateMultiple" || message == "DeleteMultiple")
            {
                GuardBulkOperation(context, service);
                return;
            }

            switch (entity)
            {
                case E.Opportunity:
                    GuardOpportunity(context, service);
                    break;
                case E.OpportunityLine:
                    GuardLine(context, service);
                    break;
                case E.Lead:
                    GuardLead(context, service);
                    break;
                case E.ApprovalRequest:
                    GuardApprovalRequest(context, service);
                    break;
                default:
                    if (BpfService.IsOpportunityBpfEntity(service, entity))
                        GuardOpportunityBpf(context);
                    break;
            }
        }

        // ── Opportunity Guard (BR10, BR12, BR24, BR25) ────────────────

        private static void GuardOpportunity(IPluginExecutionContext ctx, IOrganizationService svc)
        {
            var message = ctx.MessageName;

            if (message == "Create")
            {
                var target = (Entity)ctx.InputParameters["Target"];
                var originLeadRef = target.GetAttributeValue<EntityReference>(E.Opp_OriginatingLead);
                if (originLeadRef == null ||
                    !IsCalledFromTrustedApi(ctx, new[] { E.Api_QualifyLead }, originLeadRef.Id))
                {
                    throw new InvalidPluginExecutionException(Err.CRM005);
                }
                return;
            }

            if (message == "Delete")
                throw new InvalidPluginExecutionException("Opportunity records cannot be deleted.");

            if (message == "Assign")
                throw new InvalidPluginExecutionException(Err.CRM018);

            if (message == "SetState" || message == "SetStateDynamicEntity")
            {
                var id = ctx.InputParameters.Contains("EntityMoniker") && ctx.InputParameters["EntityMoniker"] is EntityReference er
                    ? er.Id
                    : ctx.PrimaryEntityId;

                if (!IsCalledFromTrustedApi(ctx, new[] { E.Api_TransitionOpportunity }, id))
                    throw new InvalidPluginExecutionException(Err.CRM006 + " (Opportunity state changes must use EXT11)");
                return;
            }

            if (message == "Update")
            {
                var target = (Entity)ctx.InputParameters["Target"];
                if (IsCalledFromTrustedApi(ctx, TrustedOpportunityMutatingApis, target.Id))
                    return;

                var pre = EntityExtensions.GetPreImageOrRetrieve(
                    ctx, svc, E.Opportunity, target.Id,
                    E.StateCode, E.Opp_Stage, E.Opp_Name, E.Opp_NextFollowUp,
                    E.Opp_ExpectedClose, E.Opp_Need, E.Opp_DecisionMaker,
                    E.Opp_NextStep, E.Opp_ProposalSummary);

                var currentState = pre.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value;
                if (currentState == SC.Inactive)
                    throw new InvalidPluginExecutionException(Err.CRM006 + " (Opportunity is closed)");

                foreach (var key in target.Attributes.Keys)
                {
                    if (ProtectedOppFields.Contains(key))
                        throw new InvalidPluginExecutionException(
                            Err.CRM006 + $" (Field '{key}' is server-managed and cannot be directly modified)");
                }

                var budget = target.Contains(E.Opp_Budget) ? target.GetAttributeValue<Money>(E.Opp_Budget) : null;
                if (budget != null && budget.Value < 0m)
                    throw new InvalidPluginExecutionException(Err.CRM006 + " (Budget cannot be negative)");

                // BR12 & DM06: cannot clear required fields while Open or after stage progression
                var effName     = EntityExtensions.GetEffective<string>(target, pre, E.Opp_Name);
                var effFollowUp = EntityExtensions.GetEffective<DateTime?>(target, pre, E.Opp_NextFollowUp);
                var effExpClose = EntityExtensions.GetEffective<DateTime?>(target, pre, E.Opp_ExpectedClose);

                if (string.IsNullOrWhiteSpace(effName))
                    throw new InvalidPluginExecutionException(Err.CRM007 + " (Opportunity name cannot be cleared)");
                if (!effFollowUp.HasValue)
                    throw new InvalidPluginExecutionException(Err.CRM007 + " (Next follow-up date cannot be cleared while Open)");
                if (!effExpClose.HasValue)
                    throw new InvalidPluginExecutionException(Err.CRM007 + " (Expected close date cannot be cleared)");

                var stage = pre.GetAttributeValue<OptionSetValue>(E.Opp_Stage)?.Value ?? SC.Stage_Qualify;
                if (stage >= SC.Stage_Develop)
                {
                    if (string.IsNullOrWhiteSpace(EntityExtensions.GetEffective<string>(target, pre, E.Opp_Need)))
                        throw new InvalidPluginExecutionException(Err.CRM007 + " (Need cannot be cleared after entering Develop)");
                    if (string.IsNullOrWhiteSpace(EntityExtensions.GetEffective<string>(target, pre, E.Opp_DecisionMaker)))
                        throw new InvalidPluginExecutionException(Err.CRM007 + " (Decision maker cannot be cleared after entering Develop)");
                    if (string.IsNullOrWhiteSpace(EntityExtensions.GetEffective<string>(target, pre, E.Opp_NextStep)))
                        throw new InvalidPluginExecutionException(Err.CRM007 + " (Next step cannot be cleared after entering Develop)");
                }

                if (stage >= SC.Stage_Propose)
                {
                    if (string.IsNullOrWhiteSpace(EntityExtensions.GetEffective<string>(target, pre, E.Opp_ProposalSummary)))
                        throw new InvalidPluginExecutionException(Err.CRM007 + " (Proposal summary cannot be cleared after entering Propose)");
                }
            }
        }

        // ── Opportunity Line Guard (BR15, BR16, §7.3) ─────────────────

        private static void GuardLine(IPluginExecutionContext ctx, IOrganizationService svc)
        {
            var message = ctx.MessageName;

            if (message == "Assign")
                throw new InvalidPluginExecutionException(Err.CRM018);

            // Normal Line Edit/Update is prohibited by DM07/BR16
            if (message == "Update")
                throw new InvalidPluginExecutionException(Err.CRM010);

            if (message == "Create")
            {
                var target = (Entity)ctx.InputParameters["Target"];
                var oppRef = target.GetAttributeValue<EntityReference>(E.Line_Opportunity);
                if (oppRef == null ||
                    !IsCalledFromTrustedApi(ctx, new[] { E.Api_EditOpportunityLine }, oppRef.Id))
                {
                    throw new InvalidPluginExecutionException(Err.CRM010);
                }
                return;
            }

            if (message == "Delete")
            {
                var targetRef = (EntityReference)ctx.InputParameters["Target"];
                var line = EntityExtensions.GetPreImageOrRetrieve(ctx, svc, E.OpportunityLine, targetRef.Id, E.Line_Opportunity);
                var oppRef = line.GetAttributeValue<EntityReference>(E.Line_Opportunity);
                if (oppRef == null ||
                    !IsCalledFromTrustedApi(ctx, new[] { E.Api_EditOpportunityLine }, oppRef.Id))
                {
                    throw new InvalidPluginExecutionException(Err.CRM010);
                }
                return;
            }

            throw new InvalidPluginExecutionException(Err.CRM010);
        }

        // ── Lead Guard (BR01, BR02, BR06, BR07) ───────────────────────

        private static void GuardLead(IPluginExecutionContext ctx, IOrganizationService svc)
        {
            var message = ctx.MessageName;

            if (message == "Create")
            {
                var target = (Entity)ctx.InputParameters["Target"];
                ValidateLeadCreate(target, svc);
                return;
            }

            if (message == "Delete")
                throw new InvalidPluginExecutionException("Lead records cannot be deleted.");

            if (message == "Assign")
                throw new InvalidPluginExecutionException(Err.CRM018);

            if (message == "SetState" || message == "SetStateDynamicEntity")
            {
                var id = ctx.InputParameters.Contains("EntityMoniker") && ctx.InputParameters["EntityMoniker"] is EntityReference er
                    ? er.Id
                    : ctx.PrimaryEntityId;

                if (IsCalledFromTrustedApi(ctx, new[] { E.Api_QualifyLead }, id))
                    return;

                var newState = ctx.InputParameters.Contains("State") && ctx.InputParameters["State"] is OptionSetValue st
                    ? st.Value : -1;
                var newStatus = ctx.InputParameters.Contains("Status") && ctx.InputParameters["Status"] is OptionSetValue sc
                    ? sc.Value : -1;

                var current = svc.Retrieve(E.Lead, id, new ColumnSet(
                    E.StateCode, E.StatusCode, E.Lead_Opportunity,
                    E.Lead_DisqualReason, E.Lead_DisqualComments, E.Lead_DuplicateOf));

                if (current.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value == SC.Inactive || newState == SC.Active)
                    throw new InvalidPluginExecutionException(Err.CRM005 + " (Closed Lead cannot be reopened or modified)");

                if (newState == SC.Inactive)
                {
                    if (newStatus == SC.Lead_Qualified)
                        throw new InvalidPluginExecutionException(Err.CRM005 + " (Use EXT10 QualifyLead to qualify a Lead)");

                    ValidateLeadDisqualificationFields(
                        id,
                        current.GetAttributeValue<OptionSetValue>(E.Lead_DisqualReason)?.Value,
                        current.GetAttributeValue<string>(E.Lead_DisqualComments),
                        current.GetAttributeValue<EntityReference>(E.Lead_DuplicateOf));
                }
                return;
            }

            if (message == "Update")
            {
                var target = (Entity)ctx.InputParameters["Target"];
                if (IsCalledFromTrustedApi(ctx, new[] { E.Api_QualifyLead }, target.Id))
                    return;

                var pre = EntityExtensions.GetPreImageOrRetrieve(
                    ctx, svc, E.Lead, target.Id,
                    E.StateCode, E.StatusCode, E.Lead_Name, E.Lead_LastName,
                    E.Lead_Email, E.Lead_Phone, E.Lead_NextStep, E.Lead_NextFollowUpDate,
                    E.Lead_DisqualReason, E.Lead_DisqualComments, E.Lead_DuplicateOf,
                    E.Lead_Opportunity, E.Lead_DisqualifiedOn);

                var currentState  = pre.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value;
                var currentStatus = pre.GetAttributeValue<OptionSetValue>(E.StatusCode)?.Value;

                if (currentState == SC.Inactive)
                    throw new InvalidPluginExecutionException(Err.CRM005 + " (Cannot modify or reopen a closed Lead)");

                foreach (var key in target.Attributes.Keys)
                {
                    if (ProtectedLeadResultFields.Contains(key))
                        throw new InvalidPluginExecutionException(
                            Err.CRM006 + $" (Field '{key}' is set during qualification and cannot be manually modified)");
                }

                if (target.Contains(E.TransactionCurrencyId))
                    ValidationService.ValidateBaseCurrency(
                        svc, target.GetAttributeValue<EntityReference>(E.TransactionCurrencyId), Err.CRM002);

                var newState  = EntityExtensions.GetEffectiveOptionSet(target, pre, E.StateCode) ?? SC.Active;
                var newStatus = EntityExtensions.GetEffectiveOptionSet(target, pre, E.StatusCode) ?? SC.Lead_New;

                if (newStatus == SC.Lead_Qualified)
                    throw new InvalidPluginExecutionException(Err.CRM005 + " (Use EXT10 QualifyLead to qualify a Lead)");

                // Prevent forging vn_disqualifiedon without disqualifying
                var isDisqualifying = newState == SC.Inactive || newStatus == SC.Lead_Disqualified;
                if (!isDisqualifying && target.Contains(E.Lead_DisqualifiedOn))
                    throw new InvalidPluginExecutionException(Err.CRM006 + " (vn_disqualifiedon is server-set on Disqualify)");

                // Common Open Lead field checks (BR01 / DM04)
                var effName     = EntityExtensions.GetEffective<string>(target, pre, E.Lead_Name);
                var effLastName = EntityExtensions.GetEffective<string>(target, pre, E.Lead_LastName);
                var effEmail    = EntityExtensions.GetEffective<string>(target, pre, E.Lead_Email);
                var effPhone    = EntityExtensions.GetEffective<string>(target, pre, E.Lead_Phone);
                var effFollowUp = EntityExtensions.GetEffective<DateTime?>(target, pre, E.Lead_NextFollowUpDate);
                var effNextStep = EntityExtensions.GetEffective<string>(target, pre, E.Lead_NextStep);

                if (string.IsNullOrWhiteSpace(effName))
                    throw new InvalidPluginExecutionException(Err.CRM001 + " (Topic is required)");
                if (string.IsNullOrWhiteSpace(effLastName))
                    throw new InvalidPluginExecutionException(Err.CRM001 + " (Last name is required)");
                if (string.IsNullOrWhiteSpace(effEmail) && string.IsNullOrWhiteSpace(effPhone))
                    throw new InvalidPluginExecutionException(Err.CRM001 + " (Email or Phone is required on an Open Lead)");

                if (target.Contains(E.Lead_Email) && !string.IsNullOrWhiteSpace(effEmail))
                    ValidationService.ValidateEmailFormat(effEmail, Err.CRM001);
                if (target.Contains(E.Lead_Phone) && !string.IsNullOrWhiteSpace(effPhone))
                    ValidationService.ValidatePhoneFormat(effPhone, Err.CRM001);

                var budget = target.Contains(E.Lead_Budget) ? target.GetAttributeValue<Money>(E.Lead_Budget) : null;
                if (budget != null && budget.Value < 0m)
                    throw new InvalidPluginExecutionException(Err.CRM001 + " (Budget cannot be negative)");

                if (!isDisqualifying)
                {
                    if (!effFollowUp.HasValue)
                        throw new InvalidPluginExecutionException(Err.CRM001 + " (Next follow-up date is required while Open)");

                    // BR02: Mark Contacted (or already Contacted) requires nonblank Next Step
                    if (newStatus == SC.Lead_Contacted || currentStatus == SC.Lead_Contacted)
                    {
                        if (string.IsNullOrWhiteSpace(effNextStep))
                            throw new InvalidPluginExecutionException(
                                Err.CRM001 + " (Next Step is required for a Contacted Lead)");
                    }
                }
                else
                {
                    // BR07: Valid Disqualify transition
                    if (pre.Contains(E.Lead_Opportunity) && pre[E.Lead_Opportunity] != null)
                        throw new InvalidPluginExecutionException(Err.CRM005 + " (Already qualified)");

                    var reason   = EntityExtensions.GetEffectiveOptionSet(target, pre, E.Lead_DisqualReason);
                    var comments = EntityExtensions.GetEffective<string>(target, pre, E.Lead_DisqualComments);
                    var dupOf    = EntityExtensions.GetEffective<EntityReference>(target, pre, E.Lead_DuplicateOf);

                    ValidateLeadDisqualificationFields(target.Id, reason, comments, dupOf);

                    // Enforce server state/status and UTC DisqualifiedOn timestamp (BR07, DM04)
                    target[E.StateCode]           = new OptionSetValue(SC.Inactive);
                    target[E.StatusCode]          = new OptionSetValue(SC.Lead_Disqualified);
                    target[E.Lead_DisqualifiedOn] = DateTime.UtcNow;
                }
            }
        }

        private static void ValidateLeadCreate(Entity target, IOrganizationService svc)
        {
            var status = target.GetAttributeValue<OptionSetValue>(E.StatusCode)?.Value;
            var state  = target.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value;

            if ((state.HasValue && state.Value != SC.Active) ||
                status == SC.Lead_Qualified || status == SC.Lead_Disqualified)
            {
                throw new InvalidPluginExecutionException(Err.CRM001 + " (New Lead must be created Active)");
            }

            foreach (var f in ProtectedLeadResultFields)
            {
                if (target.Contains(f) && target[f] != null)
                    throw new InvalidPluginExecutionException(Err.CRM006 + $" (Field '{f}' cannot be supplied on Create)");
            }
            if (target.Contains(E.Lead_DisqualifiedOn) && target[E.Lead_DisqualifiedOn] != null)
                throw new InvalidPluginExecutionException(Err.CRM006 + " (vn_disqualifiedon cannot be supplied on Create)");

            if (target.Contains(E.TransactionCurrencyId))
                ValidationService.ValidateBaseCurrency(
                    svc, target.GetAttributeValue<EntityReference>(E.TransactionCurrencyId), Err.CRM001);

            if (string.IsNullOrWhiteSpace(target.GetAttributeValue<string>(E.Lead_Name)))
                throw new InvalidPluginExecutionException(Err.CRM001 + " (Topic is required)");
            if (string.IsNullOrWhiteSpace(target.GetAttributeValue<string>(E.Lead_LastName)))
                throw new InvalidPluginExecutionException(Err.CRM001 + " (Last name is required)");

            var email = target.GetAttributeValue<string>(E.Lead_Email);
            var phone = target.GetAttributeValue<string>(E.Lead_Phone);
            if (string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(phone))
                throw new InvalidPluginExecutionException(Err.CRM001 + " (Email or Phone is required)");
            if (!string.IsNullOrWhiteSpace(email))
                ValidationService.ValidateEmailFormat(email, Err.CRM001);
            if (!string.IsNullOrWhiteSpace(phone))
                ValidationService.ValidatePhoneFormat(phone, Err.CRM001);

            if (!target.GetAttributeValue<DateTime?>(E.Lead_NextFollowUpDate).HasValue)
                throw new InvalidPluginExecutionException(Err.CRM001 + " (Next follow-up date is required)");

            var budget = target.GetAttributeValue<Money>(E.Lead_Budget);
            if (budget != null && budget.Value < 0m)
                throw new InvalidPluginExecutionException(Err.CRM001 + " (Budget cannot be negative)");

            // Default Source=Referral, Rating=Warm per BR01 if omitted
            if (!target.Contains(E.Lead_Source) || target[E.Lead_Source] == null)
                target[E.Lead_Source] = new OptionSetValue(SC.LeadSource_Referral);
            if (!target.Contains(E.Lead_Rating) || target[E.Lead_Rating] == null)
                target[E.Lead_Rating] = new OptionSetValue(SC.LeadRating_Warm);
        }

        private static void ValidateLeadDisqualificationFields(
            Guid leadId,
            int? reason,
            string comments,
            EntityReference dupOf)
        {
            var validReasons = new[]
            {
                SC.Disq_NoFit, SC.Disq_NoBudget, SC.Disq_NoResponse, SC.Disq_Duplicate
            };

            if (!reason.HasValue || !validReasons.Contains(reason.Value))
                throw new InvalidPluginExecutionException(
                    Err.CRM001 + " (Disqualifying a Lead requires a valid Disqualification Reason)");

            if (string.IsNullOrWhiteSpace(comments == null ? null : comments.Trim()))
                throw new InvalidPluginExecutionException(
                    Err.CRM001 + " (Disqualifying a Lead requires nonblank trimmed comments)");

            if (reason.Value == SC.Disq_Duplicate)
            {
                if (dupOf == null || dupOf.Id == Guid.Empty || dupOf.Id == leadId)
                    throw new InvalidPluginExecutionException(
                        Err.CRM001 + " (Duplicate disqualification requires another referenced Lead)");
            }
        }

        // ── Approval Request & BPF Guards (BR20, BR21, §6.2 F-02) ─────

        private static void GuardApprovalRequest(IPluginExecutionContext ctx, IOrganizationService svc)
        {
            if (ctx.MessageName == "Delete" ||
                ctx.MessageName == "Assign" ||
                ctx.MessageName == "SetState" ||
                ctx.MessageName == "SetStateDynamicEntity")
            {
                throw new InvalidPluginExecutionException(Err.CRM013 + " (Approval requests are server-managed history)");
            }

            Guid? parentOppId = null;
            if (ctx.MessageName == "Create" &&
                ctx.InputParameters.Contains("Target") &&
                ctx.InputParameters["Target"] is Entity newAr)
            {
                parentOppId = newAr.GetAttributeValue<EntityReference>(E.AR_Opportunity)?.Id;
            }
            else if (ctx.MessageName == "Update" &&
                     ctx.InputParameters.Contains("Target") &&
                     ctx.InputParameters["Target"] is Entity updAr)
            {
                var pre = EntityExtensions.GetPreImageOrRetrieve(ctx, svc, E.ApprovalRequest, updAr.Id, E.AR_Opportunity);
                parentOppId = pre.GetAttributeValue<EntityReference>(E.AR_Opportunity)?.Id;
            }

            if (parentOppId.HasValue &&
                IsCalledFromTrustedApi(ctx, new[] { E.Api_EditOpportunityLine, E.Api_ManageDealApproval }, parentOppId.Value))
            {
                return;
            }

            throw new InvalidPluginExecutionException(Err.CRM013 + " (Approval requests are managed by the server)");
        }

        private static void GuardOpportunityBpf(IPluginExecutionContext ctx)
        {
            if (ctx.MessageName == "Create" || ctx.MessageName == "Update")
            {
                if (IsCalledFromTrustedApi(ctx, new[] { E.Api_QualifyLead, E.Api_TransitionOpportunity }))
                    return;
            }
            throw new InvalidPluginExecutionException(
                Err.CRM006 + " (Opportunity BPF stage is server-mirrored and cannot be directly changed)");
        }

        private static void GuardBulkOperation(IPluginExecutionContext ctx, IOrganizationService svc)
        {
            var entity = ctx.PrimaryEntityName;
            if (entity == E.OpportunityLine)
                throw new InvalidPluginExecutionException(Err.CRM010);
            if (entity == E.ApprovalRequest)
                throw new InvalidPluginExecutionException(Err.CRM013 + " (Bulk writes to Approval Requests are prohibited)");
            if (entity == E.Opportunity)
                throw new InvalidPluginExecutionException(Err.CRM006 + " (Bulk writes to Opportunities are prohibited)");
            if (BpfService.IsOpportunityBpfEntity(svc, entity))
                throw new InvalidPluginExecutionException(Err.CRM006 + " (Bulk writes to Opportunity BPF are prohibited)");
            if (entity == E.Lead)
                throw new InvalidPluginExecutionException(Err.CRM005 + " (Bulk writes to Leads are prohibited)");
        }
    }
}
