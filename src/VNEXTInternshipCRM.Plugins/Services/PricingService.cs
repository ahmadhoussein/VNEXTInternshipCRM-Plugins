using System;
using System.Collections.Generic;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;

namespace VNEXTInternshipCRM.Plugins.Services
{
    public static class PricingService
    {
        /// <summary>
        /// Calculates Line amounts using exact midpoint-away-from-zero rounding.
        /// Example: Qty 3 × Price 100.0050 at 10% → Gross 300.02, Discount 30.00, Net 270.02
        /// </summary>
        public static (decimal gross, decimal discountAmount, decimal net) CalculateLineAmounts(
            decimal quantity,
            decimal snapshotUnitPrice,
            decimal discountPercent)
        {
            var gross          = Math.Round(quantity * snapshotUnitPrice, 2, MidpointRounding.AwayFromZero);
            var discountAmount = Math.Round(gross * discountPercent / 100m, 2, MidpointRounding.AwayFromZero);
            var net            = gross - discountAmount;

            if (gross > SC.MaxTotal)
                throw new InvalidPluginExecutionException(Err.CRM009 + " (Gross amount exceeds maximum)");
            if (net < 0m)
                throw new InvalidPluginExecutionException(Err.CRM009 + " (Net amount cannot be negative)");

            return (gross, discountAmount, net);
        }

        /// <summary>
        /// Recalculates Opportunity Total and MaxDiscount by summing all active Lines.
        /// Returns (total, maxDiscount). Both are 0 when no lines exist.
        /// </summary>
        public static (decimal total, decimal maxDiscount) RecalculateTotals(
            IOrganizationService svc,
            Guid opportunityId)
        {
            var query = new QueryExpression(E.OpportunityLine)
            {
                ColumnSet = new ColumnSet(E.Line_NetAmount, E.Line_DiscountPct),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression(E.Line_Opportunity, ConditionOperator.Equal, opportunityId),
                        new ConditionExpression(E.StateCode, ConditionOperator.Equal, SC.Active)
                    }
                }
            };

            var results = svc.RetrieveMultiple(query).Entities;

            var total       = 0m;
            var maxDiscount = 0m;

            foreach (var line in results)
            {
                total       += line.GetAttributeValue<Money>(E.Line_NetAmount)?.Value ?? 0m;
                var disc     = line.GetAttributeValue<decimal>(E.Line_DiscountPct);
                if (disc > maxDiscount) maxDiscount = disc;
            }

            if (total > SC.MaxTotal)
                throw new InvalidPluginExecutionException(Err.CRM009 + $" (Total {total} exceeds maximum 1,000,000,000)");

            return (Math.Round(total, 2, MidpointRounding.AwayFromZero), Math.Round(maxDiscount, 2, MidpointRounding.AwayFromZero));
        }

        /// <summary>
        /// Applies supersession logic to any existing current approval when a Line is added/removed.
        /// Per BR19: Pending/Approved → Superseded. Rejected → keep Rejected, clear pointer.
        /// </summary>
        public static void InvalidateCurrentApproval(
            IOrganizationService callerSvc,
            IOrganizationService writerSvc,
            Entity opportunity,
            ITracingService trace)
        {
            var approvalRef = opportunity.GetAttributeValue<EntityReference>(E.Opp_CurrentApproval);
            if (approvalRef == null) return;

            var ar = callerSvc.Retrieve(E.ApprovalRequest, approvalRef.Id, new ColumnSet(E.AR_Result));
            var currentResult = ar.GetAttributeValue<OptionSetValue>(E.AR_Result)?.Value;

            if (currentResult == SC.AR_Pending || currentResult == SC.AR_Approved)
            {
                // Sales roles have Read-only on vn_approvalrequest (SR01/SR03), so use scoped internal writer when configured
                var effectiveWriter = writerSvc ?? callerSvc;
                var update = new Entity(E.ApprovalRequest, approvalRef.Id)
                {
                    [E.AR_Result] = new OptionSetValue(SC.AR_Superseded)
                };
                effectiveWriter.Update(update);
                trace.Trace($"[Pricing] Approval {approvalRef.Id} -> Superseded");
            }
            else if (currentResult == SC.AR_Rejected)
            {
                // Leave Rejected history unchanged — just clear the pointer
                trace.Trace($"[Pricing] Approval {approvalRef.Id} was Rejected — keeping history, clearing pointer");
            }

            // Clear the pointer on Opportunity using authorized caller service
            var oppUpdate = new Entity(E.Opportunity, opportunity.Id)
            {
                [E.Opp_CurrentApproval] = null
            };
            callerSvc.Update(oppUpdate);
        }
    }
}
