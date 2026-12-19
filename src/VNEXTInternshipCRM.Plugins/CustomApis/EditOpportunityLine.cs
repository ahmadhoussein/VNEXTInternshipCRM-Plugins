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
    /// EXT12 — vn_EditOpportunityLine (Opportunity-bound Action, Main Operation PluginType).
    /// Operations: Add, Remove (§7.3).
    /// </summary>
    public class EditOpportunityLine : PluginBase
    {
        private const int ErrorCodeDuplicateId = -2147220937;

        protected override void Execute(
            IPluginExecutionContext context,
            IOrganizationService service,
            IOrganizationServiceFactory factory,
            ITracingService trace,
            string correlationId)
        {
            RequireSynchronousTransaction(context);

            var target     = GetInput<EntityReference>(context, "Target");
            var operation  = GetStringInput(context, "Operation");
            var rowVersion = GetStringInput(context, "ExpectedRowVersion");
            var lineId     = GetRequiredGuidInput(context, "LineId", Err.CRM008);

            if (operation != "Add" && operation != "Remove")
                throw new InvalidPluginExecutionException(
                    $"CRM008: Invalid operation '{operation}'. Must be Add or Remove.");

            trace.Trace($"[EXT12] Operation={operation} Opportunity={target.Id} LineId={lineId}");

            // Validate Add inputs before parent mutation
            Guid productId = Guid.Empty;
            decimal quantity = 0m;
            decimal discountPct = 0m;
            if (operation == "Add")
            {
                productId   = GetRequiredGuidInput(context, "ProductId", Err.CRM008);
                quantity    = GetDecimalInput(context, "Quantity", Err.CRM008);
                discountPct = GetDecimalInput(context, "DiscountPercent", Err.CRM008);
                ValidationService.ValidateLineInputs(service, quantity, discountPct);
            }

            // ── Concurrency: first parent-coordinated latch (§6.3, EXT02) ──
            ConcurrencyService.CompareAndBump(service, target, rowVersion, trace);

            // ── Retrieve Opportunity ─────────────────────────────────
            var opp = service.Retrieve(E.Opportunity, target.Id, new ColumnSet(
                E.OwnerId, E.StateCode, E.StatusCode,
                E.Opp_Total, E.Opp_MaxDiscount, E.Opp_CurrentApproval,
                E.Opp_CommandSequence, E.TransactionCurrencyId));

            if (opp.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM006 + " (Opportunity is closed — cannot modify Lines)");

            var oppCurrency = opp.GetAttributeValue<EntityReference>(E.TransactionCurrencyId);
            ValidationService.ValidateBaseCurrency(service, oppCurrency, Err.CRM009);

            if (operation == "Add")
            {
                var product = service.Retrieve(E.Product, productId, new ColumnSet(
                    E.Prod_Name, E.Prod_SKU, E.Prod_UnitPrice, E.StateCode, E.TransactionCurrencyId));
                ValidationService.ValidateProduct(product);

                var prodCurrency = product.GetAttributeValue<EntityReference>(E.TransactionCurrencyId);
                ValidationService.ValidateBaseCurrency(service, prodCurrency, Err.CRM008);
                ValidationService.ValidateMatchingCurrency(oppCurrency, prodCurrency, Err.CRM008);

                var snapshotName  = product.GetAttributeValue<string>(E.Prod_Name);
                var snapshotSku   = product.GetAttributeValue<string>(E.Prod_SKU);
                var snapshotPrice = product.GetAttributeValue<Money>(E.Prod_UnitPrice)?.Value ?? 0m;

                var (gross, discountAmount, net) = PricingService.CalculateLineAmounts(quantity, snapshotPrice, discountPct);

                var line = new Entity(E.OpportunityLine) { Id = lineId };
                line[E.Line_Opportunity]    = new EntityReference(E.Opportunity, target.Id);
                line[E.Line_Product]        = new EntityReference(E.Product, productId);
                line[E.Line_SnapshotSKU]    = snapshotSku;
                line[E.Line_SnapshotName]   = snapshotName;
                line[E.Line_UnitPrice]      = new Money(snapshotPrice);
                line[E.Line_Quantity]       = quantity;
                line[E.Line_DiscountPct]    = discountPct;
                line[E.Line_GrossAmount]    = new Money(gross);
                line[E.Line_DiscountAmount] = new Money(discountAmount);
                line[E.Line_NetAmount]      = new Money(net);
                line[E.OwnerId]             = opp.GetAttributeValue<EntityReference>(E.OwnerId);
                line["vn_name"]             = snapshotName;

                var lineCurrency = prodCurrency ?? oppCurrency;
                if (lineCurrency != null)
                    line[E.TransactionCurrencyId] = lineCurrency;

                try
                {
                    service.Create(line);
                    trace.Trace($"[EXT12] Created Line {lineId}");
                }
                catch (FaultException<OrganizationServiceFault> fex) when (
                    fex.Detail != null && fex.Detail.ErrorCode == ErrorCodeDuplicateId)
                {
                    // Throw clean conflict — rolls back CompareAndBump and never leaks cross-Opp GUIDs (§7.3)
                    throw new InvalidPluginExecutionException(
                        Err.CRM008 + " (Duplicate LineId conflict — inspect this Opportunity's Lines before retrying)");
                }
                catch (Exception ex) when (
                    ex.Message.IndexOf("duplicate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    ex.Message.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    throw new InvalidPluginExecutionException(
                        Err.CRM008 + " (Duplicate LineId conflict — inspect this Opportunity's Lines before retrying)");
                }
            }
            else // Remove
            {
                Entity existingLine;
                try
                {
                    existingLine = service.Retrieve(E.OpportunityLine, lineId,
                        new ColumnSet(E.Line_Opportunity));
                }
                catch
                {
                    throw new InvalidPluginExecutionException(Err.CRM010 + " (Line not found)");
                }

                var parentRef = existingLine.GetAttributeValue<EntityReference>(E.Line_Opportunity);
                if (parentRef == null || parentRef.Id != target.Id)
                    throw new InvalidPluginExecutionException(Err.CRM010 + " (Line does not belong to this Opportunity)");

                service.Delete(E.OpportunityLine, lineId);
                trace.Trace($"[EXT12] Deleted Line {lineId}");
            }

            // ── Recalculate authoritative Totals ─────────────────────
            var (newTotal, newMaxDiscount) = PricingService.RecalculateTotals(service, target.Id);
            trace.Trace($"[EXT12] New Total={newTotal} MaxDiscount={newMaxDiscount}");

            // ── Update Opportunity totals & business-progress stamp ──
            service.Update(new Entity(E.Opportunity, target.Id)
            {
                [E.Opp_Total]          = new Money(newTotal),
                [E.Opp_MaxDiscount]    = newMaxDiscount,
                [E.Opp_LastProgressOn] = DateTime.UtcNow
            });

            // ── Invalidate current approval atomically (BR19) ────────
            var freshOpp = service.Retrieve(E.Opportunity, target.Id,
                new ColumnSet(E.Opp_CurrentApproval));
            var writerSvc = InternalWriterService.TryGetConfiguredWriter(service, factory, trace);
            PricingService.InvalidateCurrentApproval(service, writerSvc, freshOpp, trace);

            // ── Set typed outputs (§7.3) ─────────────────────────────
            SetOutput(context, "LineId",            lineId);
            SetOutput(context, "Total",             newTotal);
            SetOutput(context, "WasAlreadyApplied", false);
            SetOutput(context, "CorrelationId",     correlationId);
        }
    }
}
