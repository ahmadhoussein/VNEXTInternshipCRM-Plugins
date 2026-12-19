using System;
using System.Globalization;
using System.Linq;
using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;

namespace VNEXTInternshipCRM.Plugins.Services
{
    /// <summary>
    /// EXT01 — Shared domain validation rules used by all Custom APIs and Guards.
    /// Implements BR01–BR24, DM04–DM07, DM09, and §1.1 policies.
    /// </summary>
    public static class ValidationService
    {
        private static readonly Regex SkuRegex   = new Regex("^[A-Z0-9-]+$", RegexOptions.Compiled);
        private static readonly Regex PhoneRegex = new Regex(@"^[0-9+\-\s().]{3,50}$", RegexOptions.Compiled);

        // ── Policy & Format Helpers ───────────────────────────────────

        /// <summary>
        /// Reads a raw string value from Dataverse environmentvariabledefinition/value if present and readable (§1.1).
        /// Returns null when absent or inaccessible.
        /// </summary>
        public static string GetEnvironmentVariableRaw(IOrganizationService svc, string schemaName)
        {
            try
            {
                var defQ = new QueryExpression("environmentvariabledefinition")
                {
                    ColumnSet = new ColumnSet("environmentvariabledefinitionid", "defaultvalue"),
                    Criteria = { Conditions = { new ConditionExpression("schemaname", ConditionOperator.Equal, schemaName) } },
                    TopCount = 1
                };
                var defs = svc.RetrieveMultiple(defQ).Entities;
                if (defs.Count == 0) return null;

                var def = defs[0];
                var valQ = new QueryExpression("environmentvariablevalue")
                {
                    ColumnSet = new ColumnSet("value"),
                    Criteria = { Conditions = { new ConditionExpression("environmentvariabledefinitionid", ConditionOperator.Equal, def.Id) } },
                    TopCount = 1
                };
                var vals = svc.RetrieveMultiple(valQ).Entities;
                return vals.Count > 0
                    ? vals[0].GetAttributeValue<string>("value")
                    : def.GetAttributeValue<string>("defaultvalue");
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Reads a decimal environment variable definition/value with fallback to fixed policy defaults (§1.1).
        /// </summary>
        public static decimal GetPolicyDecimal(IOrganizationService svc, string schemaName, decimal fallback)
        {
            var raw = GetEnvironmentVariableRaw(svc, schemaName);
            decimal parsed;
            if (!string.IsNullOrWhiteSpace(raw) &&
                decimal.TryParse(raw.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out parsed))
            {
                return parsed;
            }
            return fallback;
        }

        public static void ValidateBaseCurrency(
            IOrganizationService svc,
            EntityReference suppliedCurrencyRef,
            string errorPrefix)
        {
            if (suppliedCurrencyRef == null) return;

            try
            {
                var orgQ = new QueryExpression("organization")
                {
                    ColumnSet = new ColumnSet("basecurrencyid"),
                    TopCount = 1
                };
                var orgs = svc.RetrieveMultiple(orgQ).Entities;
                if (orgs.Count > 0)
                {
                    var baseRef = orgs[0].GetAttributeValue<EntityReference>("basecurrencyid");
                    if (baseRef != null && baseRef.Id != suppliedCurrencyRef.Id)
                    {
                        throw new InvalidPluginExecutionException(
                            errorPrefix + " (Foreign currency values are not allowed; use the environment base currency)");
                    }
                }
            }
            catch (InvalidPluginExecutionException)
            {
                throw;
            }
            catch
            {
                // If organization table is unreadable for caller role, rely on matching-currency checks
            }
        }

        public static void ValidateMatchingCurrency(
            EntityReference firstCurrency,
            EntityReference secondCurrency,
            string errorPrefix)
        {
            if (firstCurrency != null && secondCurrency != null && firstCurrency.Id != secondCurrency.Id)
            {
                throw new InvalidPluginExecutionException(
                    errorPrefix + " (Record currency does not match the Opportunity base currency)");
            }
        }

        public static void ValidateEmailFormat(string email, string errorPrefix)
        {
            if (string.IsNullOrWhiteSpace(email)) return;
            var trimmed = email.Trim();
            try
            {
                var addr = new MailAddress(trimmed);
                if (!string.Equals(addr.Address, trimmed, StringComparison.OrdinalIgnoreCase) || !trimmed.Contains("."))
                    throw new InvalidPluginExecutionException(errorPrefix + " (Invalid email address format)");
            }
            catch (InvalidPluginExecutionException)
            {
                throw;
            }
            catch
            {
                throw new InvalidPluginExecutionException(errorPrefix + " (Invalid email address format)");
            }
        }

        public static void ValidatePhoneFormat(string phone, string errorPrefix)
        {
            if (string.IsNullOrWhiteSpace(phone)) return;
            var trimmed = phone.Trim();
            if (!PhoneRegex.IsMatch(trimmed) || !trimmed.Any(char.IsDigit))
                throw new InvalidPluginExecutionException(errorPrefix + " (Invalid phone number format)");
        }

        public static void ValidateSkuFormat(string sku, string errorPrefix)
        {
            var trimmed = sku == null ? string.Empty : sku.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || !SkuRegex.IsMatch(trimmed))
                throw new InvalidPluginExecutionException(
                    errorPrefix + " (SKU must be nonblank uppercase A–Z, digits 0–9, and hyphen '-' only)");
        }

        // ── Lead Validation ───────────────────────────────────────────

        /// <summary>
        /// Validates a Lead is in the correct state for qualification (BR03, DM04).
        /// Throws CRM001/CRM002/CRM005 on failure.
        /// </summary>
        public static void ValidateLeadForQualification(Entity lead)
        {
            var stateCode  = lead.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value;
            var statusCode = lead.GetAttributeValue<OptionSetValue>(E.StatusCode)?.Value;

            if (lead.Contains(E.Lead_Opportunity) && lead[E.Lead_Opportunity] != null)
                throw new InvalidPluginExecutionException(Err.CRM005 + " (Lead already qualified)");

            if (stateCode != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM005 + " (Lead is closed)");

            if (statusCode != SC.Lead_Contacted)
                throw new InvalidPluginExecutionException(Err.CRM001 + " (Lead must be in Contacted status to qualify)");

            var lastName    = lead.GetAttributeValue<string>(E.Lead_LastName);
            var companyName = lead.GetAttributeValue<string>(E.Lead_CompanyName);
            var email       = lead.GetAttributeValue<string>(E.Lead_Email);
            var phone       = lead.GetAttributeValue<string>(E.Lead_Phone);
            var need        = lead.GetAttributeValue<string>(E.Lead_Need);
            var nextStep    = lead.GetAttributeValue<string>(E.Lead_NextStep);
            var followUp    = lead.GetAttributeValue<DateTime?>(E.Lead_NextFollowUpDate);
            var budget      = lead.GetAttributeValue<Money>(E.Lead_Budget);

            if (string.IsNullOrWhiteSpace(lastName))
                throw new InvalidPluginExecutionException(Err.CRM002 + " (Last name is required)");
            if (string.IsNullOrWhiteSpace(companyName))
                throw new InvalidPluginExecutionException(Err.CRM002 + " (Company name is required for qualification)");
            if (string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(phone))
                throw new InvalidPluginExecutionException(Err.CRM002 + " (Email or Phone is required)");
            if (!string.IsNullOrWhiteSpace(email))
                ValidateEmailFormat(email, Err.CRM002);
            if (!string.IsNullOrWhiteSpace(phone))
                ValidatePhoneFormat(phone, Err.CRM002);
            if (string.IsNullOrWhiteSpace(need))
                throw new InvalidPluginExecutionException(Err.CRM002 + " (Business need is required for qualification)");
            if (string.IsNullOrWhiteSpace(nextStep))
                throw new InvalidPluginExecutionException(Err.CRM002 + " (Next step is required for qualification)");
            if (followUp == null)
                throw new InvalidPluginExecutionException(Err.CRM002 + " (Next follow-up date is required)");
            if (budget != null && budget.Value < 0m)
                throw new InvalidPluginExecutionException(Err.CRM002 + " (Budget cannot be negative)");
        }

        // ── Customer Selection ────────────────────────────────────────

        /// <summary>
        /// Validates the customer selection path for EXT10 (BR04, §7.1).
        /// Throws CRM003/CRM004 on invalid combinations or empty/inactive records.
        /// </summary>
        public static void ValidateCustomerSelection(
            IOrganizationService svc,
            Guid? existingAccountId,
            Guid? existingContactId)
        {
            if (existingAccountId.HasValue && existingAccountId.Value == Guid.Empty)
                throw new InvalidPluginExecutionException(Err.CRM003 + " (ExistingAccountId cannot be empty GUID)");
            if (existingContactId.HasValue && existingContactId.Value == Guid.Empty)
                throw new InvalidPluginExecutionException(Err.CRM003 + " (ExistingContactId cannot be empty GUID)");

            if (existingContactId.HasValue && !existingAccountId.HasValue)
                throw new InvalidPluginExecutionException(Err.CRM003 + " (Cannot supply a Contact without an Account)");

            if (existingAccountId.HasValue)
            {
                Entity acc;
                try
                {
                    acc = svc.Retrieve(E.Account, existingAccountId.Value,
                        new ColumnSet(E.StateCode, E.Acc_Name));
                }
                catch
                {
                    throw new InvalidPluginExecutionException(Err.CRM003 + " (Selected Account was not found or is not accessible)");
                }

                if (acc.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                    throw new InvalidPluginExecutionException(Err.CRM003 + " (Selected Account is not active)");

                if (existingContactId.HasValue)
                {
                    Entity ct;
                    try
                    {
                        ct = svc.Retrieve(E.Contact, existingContactId.Value,
                            new ColumnSet(E.StateCode, E.Ct_ParentCustomer));
                    }
                    catch
                    {
                        throw new InvalidPluginExecutionException(Err.CRM003 + " (Selected Contact was not found or is not accessible)");
                    }

                    if (ct.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                        throw new InvalidPluginExecutionException(Err.CRM003 + " (Selected Contact is not active)");

                    var parent = ct.GetAttributeValue<EntityReference>(E.Ct_ParentCustomer);
                    if (parent == null || parent.Id != existingAccountId.Value)
                        throw new InvalidPluginExecutionException(Err.CRM004);
                }
            }
        }

        // ── Stage Readiness (BR11, BR12) ────────────────────────────────

        /// <summary>
        /// Validates that an Opportunity meets all prerequisites for advancing to targetStage.
        /// </summary>
        public static void ValidateStageReadiness(
            IOrganizationService svc,
            Entity opp,
            int currentStage,
            int targetStage)
        {
            if (targetStage < SC.Stage_Develop || targetStage > SC.Stage_Close || targetStage != currentStage + 1)
                throw new InvalidPluginExecutionException(
                    Err.CRM006 + " (Only adjacent forward stage transitions Qualify -> Develop -> Propose -> Close are permitted)");

            ValidatePersistedStageRequirements(svc, opp, targetStage);
        }

        private static void ValidatePersistedStageRequirements(
            IOrganizationService svc,
            Entity opp,
            int targetStage)
        {
            var need          = opp.GetAttributeValue<string>(E.Opp_Need);
            var decisionMaker = opp.GetAttributeValue<string>(E.Opp_DecisionMaker);
            var nextStep      = opp.GetAttributeValue<string>(E.Opp_NextStep);
            var proposal      = opp.GetAttributeValue<string>(E.Opp_ProposalSummary);
            var total         = opp.GetAttributeValue<Money>(E.Opp_Total)?.Value ?? 0m;
            var expectedClose = opp.GetAttributeValue<DateTime?>(E.Opp_ExpectedClose);
            var accountRef    = opp.GetAttributeValue<EntityReference>(E.Opp_Account);
            var contactRef    = opp.GetAttributeValue<EntityReference>(E.Opp_PrimaryContact);

            // Develop and above require persisted Need, DecisionMaker, NextStep and active matching Contact/Account
            if (string.IsNullOrWhiteSpace(need))
                throw new InvalidPluginExecutionException(Err.CRM007 + " (Business need is required before Develop)");
            if (string.IsNullOrWhiteSpace(decisionMaker))
                throw new InvalidPluginExecutionException(Err.CRM007 + " (Decision maker is required before Develop)");
            if (string.IsNullOrWhiteSpace(nextStep))
                throw new InvalidPluginExecutionException(Err.CRM007 + " (Next step is required)");

            if (accountRef == null || contactRef == null)
                throw new InvalidPluginExecutionException(Err.CRM007 + " (Active Account and Primary Contact are required)");

            var acc = svc.Retrieve(E.Account, accountRef.Id, new ColumnSet(E.StateCode));
            if (acc.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM007 + " (Account is no longer active)");

            var ct = svc.Retrieve(E.Contact, contactRef.Id, new ColumnSet(E.StateCode, E.Ct_ParentCustomer));
            if (ct.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM007 + " (Primary Contact is no longer active)");
            var ctParent = ct.GetAttributeValue<EntityReference>(E.Ct_ParentCustomer);
            if (ctParent == null || ctParent.Id != accountRef.Id)
                throw new InvalidPluginExecutionException(Err.CRM004);

            if (targetStage >= SC.Stage_Propose)
            {
                if (string.IsNullOrWhiteSpace(proposal))
                    throw new InvalidPluginExecutionException(Err.CRM007 + " (Proposal summary is required before Propose)");
                if (total <= 0m || !HasActivePositiveLine(svc, opp.Id))
                    throw new InvalidPluginExecutionException(
                        Err.CRM007 + " (At least one active positive Line and positive Total are required before Propose)");
            }

            if (targetStage >= SC.Stage_Close)
            {
                if (!expectedClose.HasValue)
                    throw new InvalidPluginExecutionException(Err.CRM007 + " (Expected close date is required before Close)");
            }
        }

        private static bool HasActivePositiveLine(IOrganizationService svc, Guid opportunityId)
        {
            var q = new QueryExpression(E.OpportunityLine)
            {
                ColumnSet = new ColumnSet(E.Line_NetAmount),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression(E.Line_Opportunity, ConditionOperator.Equal, opportunityId),
                        new ConditionExpression(E.StateCode, ConditionOperator.Equal, SC.Active),
                        new ConditionExpression(E.Line_NetAmount, ConditionOperator.GreaterThan, 0m)
                    }
                },
                TopCount = 1
            };
            return svc.RetrieveMultiple(q).Entities.Count > 0;
        }

        // ── Closure Validation (BR20–BR23) ────────────────────────────

        public static void ValidateWonClosure(
            IOrganizationService svc,
            Entity opp,
            string comments,
            DateTime actualCloseDate,
            IOrganizationService privilegeLookupSvc = null)
        {
            var stage = opp.GetAttributeValue<OptionSetValue>(E.Opp_Stage)?.Value;
            var total = opp.GetAttributeValue<Money>(E.Opp_Total)?.Value ?? 0m;

            if (stage != SC.Stage_Close)
                throw new InvalidPluginExecutionException(Err.CRM014 + " (Opportunity must be in Close stage to record Won)");
            if (total <= 0m || !HasActivePositiveLine(svc, opp.Id))
                throw new InvalidPluginExecutionException(Err.CRM014 + " (At least one positive Line and positive Total are required to close as Won)");
            if (string.IsNullOrWhiteSpace(comments == null ? null : comments.Trim()))
                throw new InvalidPluginExecutionException(Err.CRM014 + " (Close comments are required)");

            ValidateCloseDate(opp, actualCloseDate);

            // Approval threshold check (§1.1, BR20, BR22, §7.4)
            if (IsApprovalRequired(svc, opp))
            {
                var approvalRef = opp.GetAttributeValue<EntityReference>(E.Opp_CurrentApproval);
                if (approvalRef == null)
                    throw new InvalidPluginExecutionException(Err.CRM012);

                var ar = svc.Retrieve(E.ApprovalRequest, approvalRef.Id, new ColumnSet(
                    E.AR_Opportunity, E.AR_Result, E.AR_Total, E.AR_MaxDiscount,
                    E.AR_DealOwner, E.AR_Approver, E.AR_Responder));

                var result = ar.GetAttributeValue<OptionSetValue>(E.AR_Result)?.Value;
                if (result != SC.AR_Approved)
                    throw new InvalidPluginExecutionException(Err.CRM012 + " (Current approval request is not Approved)");

                var arOpp       = ar.GetAttributeValue<EntityReference>(E.AR_Opportunity);
                var arOwner     = ar.GetAttributeValue<EntityReference>(E.AR_DealOwner);
                var arApprover  = ar.GetAttributeValue<EntityReference>(E.AR_Approver);
                var arResponder = ar.GetAttributeValue<EntityReference>(E.AR_Responder);
                var arTotal     = ar.GetAttributeValue<Money>(E.AR_Total)?.Value ?? -1m;
                var arMaxDisc   = ar.GetAttributeValue<decimal>(E.AR_MaxDiscount);
                var oppOwner    = opp.GetAttributeValue<EntityReference>(E.OwnerId);
                var oppBu       = opp.GetAttributeValue<EntityReference>(E.OwningBusinessUnit);
                var oppMaxDisc  = opp.GetAttributeValue<decimal>(E.Opp_MaxDiscount);

                if (arOpp == null || arOpp.Id != opp.Id ||
                    arOwner == null || oppOwner == null || arOwner.Id != oppOwner.Id ||
                    arTotal != total || arMaxDisc != oppMaxDisc)
                {
                    throw new InvalidPluginExecutionException(
                        Err.CRM012 + " (Current approved request snapshots do not match this Opportunity's current owner/totals)");
                }

                if (arApprover == null || arResponder == null || arApprover.Id != arResponder.Id)
                {
                    throw new InvalidPluginExecutionException(
                        Err.CRM012 + " (Approved request must carry a verified human Manager responder matching vn_approver)");
                }

                SecurityService.ValidateApprovedResponderAndManager(
                    privilegeLookupSvc ?? svc,
                    oppOwner.Id,
                    oppBu?.Id,
                    opp.Id,
                    arApprover.Id,
                    expectedResponderEntraId: null);
            }
        }

        public static void ValidateLostClosure(
            Entity opp,
            string comments,
            int lossReason,
            DateTime actualCloseDate)
        {
            if (opp.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM006 + " (Opportunity is already closed)");

            if (string.IsNullOrWhiteSpace(comments == null ? null : comments.Trim()))
                throw new InvalidPluginExecutionException(Err.CRM014 + " (Close comments are required for Lost)");

            var validReasons = new[]
            {
                SC.Loss_Price, SC.Loss_Timing, SC.Loss_Competitor,
                SC.Loss_NoBudget, SC.Loss_NoDecision, SC.Loss_Other
            };
            if (!validReasons.Contains(lossReason))
                throw new InvalidPluginExecutionException(Err.CRM014 + " (Invalid loss reason)");

            ValidateCloseDate(opp, actualCloseDate);
        }

        private static void ValidateCloseDate(Entity opp, DateTime actualCloseDate)
        {
            var today        = DateTime.UtcNow.Date;
            var createdOnRaw = opp.GetAttributeValue<DateTime>(E.CreatedOn);
            var createdDate  = createdOnRaw.Date;
            var closeDate    = actualCloseDate.Date;

            if (closeDate < createdDate || closeDate > today)
                throw new InvalidPluginExecutionException(
                    Err.CRM014 + $" (Actual close date must be between {createdDate:yyyy-MM-dd} and {today:yyyy-MM-dd} UTC)");
        }

        // ── Product & Line Validation (BR14–BR15, DM07) ───────────────

        public static void ValidateProductPrice(Money priceMoney)
        {
            var price = priceMoney?.Value ?? 0m;
            if (price <= 0m || price > SC.MaxUnitPrice || Math.Round(price, 4) != price)
                throw new InvalidPluginExecutionException(
                    Err.CRM008 + $" (Unit price must be > 0, ≤ {SC.MaxUnitPrice}, and at most 4 decimal places)");
        }

        public static void ValidateProduct(Entity product)
        {
            var stateCode = product.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value;
            if (stateCode != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM008 + " (Product is not active)");

            var sku = product.GetAttributeValue<string>(E.Prod_SKU);
            ValidateSkuFormat(sku, Err.CRM008);

            ValidateProductPrice(product.GetAttributeValue<Money>(E.Prod_UnitPrice));
        }

        public static void ValidateLineInputs(IOrganizationService svc, decimal quantity, decimal discountPercent)
        {
            var maxDisc = GetPolicyDecimal(svc, "vn_MaxDiscount", SC.MaxDiscountPct);

            if (quantity <= 0m || quantity > SC.MaxQuantity)
                throw new InvalidPluginExecutionException(Err.CRM008 + $" (Quantity must be > 0 and ≤ {SC.MaxQuantity})");

            if (Math.Round(quantity, 3) != quantity)
                throw new InvalidPluginExecutionException(Err.CRM008 + " (Quantity cannot have more than 3 decimal places)");

            if (discountPercent < 0m || discountPercent > maxDisc)
                throw new InvalidPluginExecutionException(Err.CRM008 + $" (Discount must be between 0% and {maxDisc}%)");

            if (Math.Round(discountPercent, 2) != discountPercent)
                throw new InvalidPluginExecutionException(Err.CRM008 + " (Discount cannot have more than 2 decimal places)");
        }

        // ── Approval Threshold (BR20, §1.1) ───────────────────────────

        /// <summary>
        /// Returns true if Total >= 50,000 OR any Line discount strictly > 10.00%.
        /// Equality cases differ: 50,000 triggers; exactly 10% alone does NOT.
        /// </summary>
        public static bool IsApprovalRequired(IOrganizationService svc, Entity opp)
        {
            var approvalAmount   = GetPolicyDecimal(svc, "vn_ApprovalAmount",   SC.ApprovalAmount);
            var approvalDiscount = GetPolicyDecimal(svc, "vn_ApprovalDiscount", SC.ApprovalDiscount);

            var total       = opp.GetAttributeValue<Money>(E.Opp_Total)?.Value ?? 0m;
            var maxDiscount = opp.GetAttributeValue<decimal>(E.Opp_MaxDiscount);
            return total >= approvalAmount || maxDiscount > approvalDiscount;
        }
    }
}
