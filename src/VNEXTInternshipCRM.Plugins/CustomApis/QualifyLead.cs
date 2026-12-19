using System;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;
using VNEXTInternshipCRM.Plugins.Helpers;
using VNEXTInternshipCRM.Plugins.Services;

namespace VNEXTInternshipCRM.Plugins.CustomApis
{
    /// <summary>
    /// EXT10 — vn_QualifyLead (Lead-bound Action, Main Operation PluginType).
    /// Converts a Contacted Lead into an Opportunity with customer selection,
    /// RowVersion check, BPF sync, and atomic rollback (§7.1).
    /// </summary>
    public class QualifyLead : PluginBase
    {
        private const int ErrorCodeDuplicateKey = -2147088238;

        protected override void Execute(
            IPluginExecutionContext context,
            IOrganizationService service,
            IOrganizationServiceFactory factory,
            ITracingService trace,
            string correlationId)
        {
            RequireSynchronousTransaction(context);

            // ── 1. Extract typed inputs (§7.1) ───────────────────────
            var target            = GetInput<EntityReference>(context, "Target");
            var rowVersion        = GetStringInput(context, "ExpectedRowVersion", required: false);
            var opportunityName   = GetStringInput(context, "OpportunityName");
            var closeDateRaw      = GetInput<DateTime>(context, "ExpectedCloseDate");
            var existingAccountId = GetOptionalGuidInput(context, "ExistingAccountId", Err.CRM003);
            var existingContactId = GetOptionalGuidInput(context, "ExistingContactId", Err.CRM003);

            if (string.IsNullOrWhiteSpace(opportunityName))
                throw new InvalidPluginExecutionException(Err.CRM002 + " (OpportunityName is required)");

            // Date Only normalization against UTC Today (§1.1, §7.0)
            var expectedCloseDate = closeDateRaw.Date;
            var utcToday          = DateTime.UtcNow.Date;
            if (expectedCloseDate < utcToday)
                throw new InvalidPluginExecutionException(Err.CRM002 + " (Expected close date cannot be earlier than UTC Today)");

            trace.Trace($"[EXT10] Target={target.Id} OppName={opportunityName} CloseDate={expectedCloseDate:yyyy-MM-dd} " +
                        $"ExistingAccount={existingAccountId} ExistingContact={existingContactId}");

            // ── 2. Retrieve Lead ─────────────────────────────────────
            var lead = service.Retrieve(E.Lead, target.Id, new ColumnSet(
                E.Lead_LastName, E.Lead_FirstName, E.Lead_CompanyName,
                E.Lead_Email, E.Lead_Phone, E.Lead_Need, E.Lead_NextStep,
                E.Lead_NextFollowUpDate, E.Lead_Budget, E.Lead_BuyingTargetDate,
                E.Lead_Account, E.Lead_Contact, E.Lead_Opportunity, E.Lead_QualifiedOn,
                E.OwnerId, E.StateCode, E.StatusCode, E.TransactionCurrencyId));

            // ── 3. Safe already-qualified readback (§7.1) ────────────
            var existingOppRef = lead.GetAttributeValue<EntityReference>(E.Lead_Opportunity);
            if (existingOppRef != null)
            {
                trace.Trace("[EXT10] Lead already qualified -> returning safe existing result");
                var prevAccId = lead.GetAttributeValue<EntityReference>(E.Lead_Account)?.Id ?? Guid.Empty;
                var prevCtId  = lead.GetAttributeValue<EntityReference>(E.Lead_Contact)?.Id ?? Guid.Empty;

                SetOutput(context, "AccountId",           prevAccId);
                SetOutput(context, "ContactId",           prevCtId);
                SetOutput(context, "OpportunityId",       existingOppRef.Id);
                SetOutput(context, "WasAlreadyQualified", true);
                SetOutput(context, "CorrelationId",       correlationId);
                return;
            }

            // ── 4. Validate Lead readiness & RowVersion (§7.1) ───────
            ValidationService.ValidateLeadForQualification(lead);
            ConcurrencyService.VerifyRowVersion(lead, rowVersion);

            var leadCurrencyRef = lead.GetAttributeValue<EntityReference>(E.TransactionCurrencyId);
            ValidationService.ValidateBaseCurrency(service, leadCurrencyRef, Err.CRM002);

            ValidationService.ValidateCustomerSelection(service, existingAccountId, existingContactId);

            // ── 5. Preserve valid Lead owner (BR05) ──────────────────
            var ownerRef = lead.GetAttributeValue<EntityReference>(E.OwnerId);
            if (ownerRef == null)
                throw new InvalidPluginExecutionException(Err.CRM002 + " (Lead must have a valid owner)");

            // ── 6. Resolve / Create Account ──────────────────────────
            EntityReference accountRef;
            bool createdAccount = false;

            if (existingAccountId.HasValue)
            {
                accountRef = new EntityReference(E.Account, existingAccountId.Value);
            }
            else
            {
                var newAccount = new Entity(E.Account)
                {
                    [E.Acc_Name] = lead.GetAttributeValue<string>(E.Lead_CompanyName).Trim(),
                    [E.Acc_Type] = new OptionSetValue(SC.AccType_Prospect),
                    [E.OwnerId]  = ownerRef
                };
                if (leadCurrencyRef != null)
                    newAccount[E.TransactionCurrencyId] = leadCurrencyRef;

                var newAccountId = service.Create(newAccount);
                accountRef     = new EntityReference(E.Account, newAccountId);
                createdAccount = true;
                trace.Trace($"[EXT10] Created Account {newAccountId}");
            }

            // ── 7. Resolve / Create Contact ──────────────────────────
            EntityReference contactRef;

            if (existingContactId.HasValue)
            {
                contactRef = new EntityReference(E.Contact, existingContactId.Value);
            }
            else
            {
                var leadEmail = lead.GetAttributeValue<string>(E.Lead_Email);
                var leadPhone = lead.GetAttributeValue<string>(E.Lead_Phone);
                var prefMethod = !string.IsNullOrWhiteSpace(leadEmail)
                    ? SC.PrefMethod_Email
                    : SC.PrefMethod_Phone;

                var newContact = new Entity(E.Contact)
                {
                    [E.Ct_LastName]        = lead.GetAttributeValue<string>(E.Lead_LastName).Trim(),
                    [E.Ct_FirstName]       = lead.GetAttributeValue<string>(E.Lead_FirstName),
                    [E.Ct_Email]           = leadEmail,
                    [E.Ct_Phone]           = leadPhone,
                    [E.Ct_ParentCustomer]  = accountRef,
                    [E.OwnerId]            = ownerRef,
                    [E.Ct_PreferredMethod] = new OptionSetValue(prefMethod),
                    [E.Ct_DoNotContact]    = false
                };
                if (leadCurrencyRef != null)
                    newContact[E.TransactionCurrencyId] = leadCurrencyRef;

                var newContactId = service.Create(newContact);
                contactRef = new EntityReference(E.Contact, newContactId);
                trace.Trace($"[EXT10] Created Contact {newContactId}");

                // Set Primary Contact only on newly created Account after both exist (BR05)
                if (createdAccount)
                {
                    service.Update(new Entity(E.Account, accountRef.Id)
                    {
                        [E.Acc_PrimaryContact] = contactRef
                    });
                }
            }

            // ── 8. Create Opportunity ────────────────────────────────
            var now = DateTime.UtcNow;
            var opp = new Entity(E.Opportunity)
            {
                [E.Opp_Name]            = opportunityName.Trim(),
                [E.Opp_Account]         = accountRef,
                [E.Opp_PrimaryContact]  = contactRef,
                [E.Opp_OriginatingLead] = new EntityReference(E.Lead, target.Id),
                [E.OwnerId]             = ownerRef,
                [E.Opp_Stage]           = new OptionSetValue(SC.Stage_Qualify),
                [E.Opp_Probability]     = SC.ProbabilityFor(SC.Stage_Qualify),
                [E.Opp_ExpectedClose]   = expectedCloseDate,
                [E.Opp_NextStep]        = lead.GetAttributeValue<string>(E.Lead_NextStep),
                [E.Opp_NextFollowUp]    = lead.GetAttributeValue<DateTime?>(E.Lead_NextFollowUpDate),
                [E.Opp_Need]            = lead.GetAttributeValue<string>(E.Lead_Need),
                [E.Opp_Total]           = new Money(0m),
                [E.Opp_MaxDiscount]     = 0m,
                [E.Opp_CommandSequence] = 0,
                [E.Opp_LastProgressOn]  = now,
                [E.Opp_StageEnteredOn]  = now,
                [E.StatusCode]          = new OptionSetValue(SC.Opp_Open)
            };

            if (leadCurrencyRef != null)
                opp[E.TransactionCurrencyId] = leadCurrencyRef;

            var budget = lead.GetAttributeValue<Money>(E.Lead_Budget);
            if (budget != null) opp[E.Opp_Budget] = budget;

            var buyTarget = lead.GetAttributeValue<DateTime?>(E.Lead_BuyingTargetDate);
            if (buyTarget.HasValue) opp[E.Opp_BuyingTarget] = buyTarget.Value;

            Guid oppId;
            try
            {
                oppId = service.Create(opp);
                trace.Trace($"[EXT10] Created Opportunity {oppId}");
            }
            catch (FaultException<OrganizationServiceFault> fex) when (
                fex.Detail != null && fex.Detail.ErrorCode == ErrorCodeDuplicateKey)
            {
                // Must throw to roll back any Account/Contact created above (§6.3, §7.1)
                throw new InvalidPluginExecutionException(
                    Err.CRM005 + " (Concurrent qualification conflict: Lead already has an Opportunity. Refresh and retry.)");
            }
            catch (Exception ex) when (
                ex.Message.IndexOf("vn_originatinglead", StringComparison.OrdinalIgnoreCase) >= 0 ||
                ex.Message.IndexOf("duplicate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                ex.Message.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) >= 0 ||
                ex.Message.IndexOf("entity key", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new InvalidPluginExecutionException(
                    Err.CRM005 + " (Concurrent qualification conflict: Lead already has an Opportunity. Refresh and retry.)");
            }

            var oppRef = new EntityReference(E.Opportunity, oppId);

            // ── 9. Close Lead as Qualified ───────────────────────────
            service.Update(new Entity(E.Lead, target.Id)
            {
                [E.StateCode]        = new OptionSetValue(SC.Inactive),
                [E.StatusCode]       = new OptionSetValue(SC.Lead_Qualified),
                [E.Lead_Account]     = accountRef,
                [E.Lead_Contact]     = contactRef,
                [E.Lead_Opportunity] = oppRef,
                [E.Lead_QualifiedOn] = now
            });
            trace.Trace($"[EXT10] Lead {target.Id} -> Qualified");

            // ── 10. Sync single BPF instance if active (§6.2 F-02) ──
            var writerSvc = InternalWriterService.TryGetConfiguredWriter(service, factory, trace);
            BpfService.MirrorOpportunityStage(service, writerSvc, oppId, SC.Stage_Qualify, trace);

            // ── 11. Set typed outputs (§7.1) ─────────────────────────
            SetOutput(context, "AccountId",           accountRef.Id);
            SetOutput(context, "ContactId",           contactRef.Id);
            SetOutput(context, "OpportunityId",       oppId);
            SetOutput(context, "WasAlreadyQualified", false);
            SetOutput(context, "CorrelationId",       correlationId);
        }
    }
}
