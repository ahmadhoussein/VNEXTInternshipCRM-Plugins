using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;
using VNEXTInternshipCRM.Plugins.Helpers;
using VNEXTInternshipCRM.Plugins.Services;

namespace VNEXTInternshipCRM.Plugins.Guards
{
    /// <summary>
    /// PL01 — MasterDataValidation
    /// Protects Account, Contact, and Product from invalid mutations (BR08, BR09, BR14, DM05, DM07, DM13).
    /// Handles both SetState and modern Update(statecode) transitions.
    ///
    /// Register Pre-Operation, Synchronous on:
    /// - account: Create, Update, SetState
    /// - contact: Create, Update, SetState
    /// - vn_product: Create, Update, Delete
    /// </summary>
    public class MasterDataValidation : PluginBase
    {
        protected override void Execute(
            IPluginExecutionContext context,
            IOrganizationService service,
            IOrganizationServiceFactory factory,
            ITracingService trace,
            string correlationId)
        {
            var entity  = context.PrimaryEntityName;
            var message = context.MessageName;

            trace.Trace($"[PL01] Entity={entity} Message={message}");

            switch (entity)
            {
                case E.Account:
                    HandleAccount(context, service);
                    break;
                case E.Contact:
                    HandleContact(context, service);
                    break;
                case E.Product:
                    HandleProduct(context, service);
                    break;
            }
        }

        // ── Account (BR08, DM05) ──────────────────────────────────────

        private static void HandleAccount(IPluginExecutionContext ctx, IOrganizationService svc)
        {
            if (ctx.MessageName == "Create" || ctx.MessageName == "Update")
            {
                var target = (Entity)ctx.InputParameters["Target"];
                if (target.Contains(E.Acc_Name) && string.IsNullOrWhiteSpace(target.GetAttributeValue<string>(E.Acc_Name)))
                    throw new InvalidPluginExecutionException(Err.CRM003 + " (Account name cannot be blank)");

                if (target.Contains(E.Acc_PrimaryContact) && target[E.Acc_PrimaryContact] != null)
                {
                    var ctRef = target.GetAttributeValue<EntityReference>(E.Acc_PrimaryContact);
                    if (ctx.MessageName == "Create")
                        throw new InvalidPluginExecutionException(
                            Err.CRM004 + " (Set Account Primary Contact after the child Contact exists under that Account)");

                    var ct = svc.Retrieve(E.Contact, ctRef.Id, new ColumnSet(E.StateCode, E.Ct_ParentCustomer));
                    if (ct.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                        throw new InvalidPluginExecutionException(Err.CRM003 + " (Primary Contact must be Active)");

                    var parent = ct.GetAttributeValue<EntityReference>(E.Ct_ParentCustomer);
                    if (parent == null || parent.Id != target.Id)
                        throw new InvalidPluginExecutionException(
                            Err.CRM004 + " (Account Primary Contact must belong to this Account)");
                }
            }

            Guid accId;
            int? newState;
            if (EntityExtensions.IsStateChangeTo(ctx, out accId, out newState) && newState == SC.Inactive)
            {
                if (HasActiveRecord(svc, E.Opportunity, E.Opp_Account, accId))
                    throw new InvalidPluginExecutionException(
                        "PL01: Cannot deactivate an Account that has active Opportunities.");
                if (HasActiveRecord(svc, E.Contact, E.Ct_ParentCustomer, accId))
                    throw new InvalidPluginExecutionException(
                        "PL01: Cannot deactivate an Account that has active Contacts.");
            }
        }

        // ── Contact (BR08, BR09, DM05) ────────────────────────────────

        private static void HandleContact(IPluginExecutionContext ctx, IOrganizationService svc)
        {
            if (ctx.MessageName == "Create")
            {
                var target = (Entity)ctx.InputParameters["Target"];
                var parentRef = target.GetAttributeValue<EntityReference>(E.Ct_ParentCustomer);
                if (parentRef == null || parentRef.LogicalName != E.Account)
                    throw new InvalidPluginExecutionException(
                        Err.CRM003 + " (Contact must belong to a specific Active Account)");

                var acc = svc.Retrieve(E.Account, parentRef.Id, new ColumnSet(E.StateCode));
                if (acc.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value != SC.Active)
                    throw new InvalidPluginExecutionException(
                        Err.CRM003 + " (Cannot create a Contact under an inactive Account)");

                ValidateContactFields(target, null);
                return;
            }

            if (ctx.MessageName == "Update")
            {
                var target = (Entity)ctx.InputParameters["Target"];
                if (target.Contains(E.Ct_ParentCustomer))
                    throw new InvalidPluginExecutionException(
                        Err.CRM004 + " (Contact Account cannot be changed after creation)");

                var pre = EntityExtensions.GetPreImageOrRetrieve(
                    ctx, svc, E.Contact, target.Id,
                    E.Ct_LastName, E.Ct_Email, E.Ct_Phone, E.Ct_PreferredMethod);

                ValidateContactFields(target, pre);
            }

            Guid contactId;
            int? newState;
            if (EntityExtensions.IsStateChangeTo(ctx, out contactId, out newState) && newState == SC.Inactive)
            {
                if (HasActiveRecord(svc, E.Opportunity, E.Opp_PrimaryContact, contactId))
                    throw new InvalidPluginExecutionException(
                        "PL01: Cannot deactivate a Contact that is the Primary Contact of active Opportunities.");

                if (HasActiveRecord(svc, E.Account, E.Acc_PrimaryContact, contactId))
                    throw new InvalidPluginExecutionException(
                        "PL01: Cannot deactivate a Contact that is set as Primary Contact of an active Account.");
            }
        }

        private static void ValidateContactFields(Entity target, Entity pre)
        {
            var lastName = EntityExtensions.GetEffective<string>(target, pre, E.Ct_LastName);
            if (string.IsNullOrWhiteSpace(lastName))
                throw new InvalidPluginExecutionException(Err.CRM003 + " (Contact last name is required)");

            var email = EntityExtensions.GetEffective<string>(target, pre, E.Ct_Email);
            var phone = EntityExtensions.GetEffective<string>(target, pre, E.Ct_Phone);
            if (string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(phone))
                throw new InvalidPluginExecutionException(Err.CRM003 + " (Contact requires email or phone)");

            if (!string.IsNullOrWhiteSpace(email))
                ValidationService.ValidateEmailFormat(email, Err.CRM003);
            if (!string.IsNullOrWhiteSpace(phone))
                ValidationService.ValidatePhoneFormat(phone, Err.CRM003);

            var pref = EntityExtensions.GetEffectiveOptionSet(target, pre, E.Ct_PreferredMethod);
            if (pre == null && !pref.HasValue)
            {
                pref = !string.IsNullOrWhiteSpace(email) ? SC.PrefMethod_Email : SC.PrefMethod_Phone;
                target[E.Ct_PreferredMethod] = new OptionSetValue(pref.Value);
            }

            if (pref == SC.PrefMethod_Email && string.IsNullOrWhiteSpace(email))
                throw new InvalidPluginExecutionException(
                    Err.CRM003 + " (Preferred contact method Email requires an email address)");
            if (pref == SC.PrefMethod_Phone && string.IsNullOrWhiteSpace(phone))
                throw new InvalidPluginExecutionException(
                    Err.CRM003 + " (Preferred contact method Phone requires a phone number)");
        }

        // ── Product (BR14, DM07, DM13) ────────────────────────────────

        private static void HandleProduct(IPluginExecutionContext ctx, IOrganizationService svc)
        {
            if (ctx.MessageName == "Delete")
            {
                var targetRef = (EntityReference)ctx.InputParameters["Target"];
                if (IsProductInUse(svc, targetRef.Id))
                    throw new InvalidPluginExecutionException(
                        Err.CRM017 + " (Referenced Product cannot be deleted)");
                return;
            }

            if (ctx.MessageName == "Create")
            {
                var target = (Entity)ctx.InputParameters["Target"];
                if (string.IsNullOrWhiteSpace(target.GetAttributeValue<string>(E.Prod_Name)))
                    throw new InvalidPluginExecutionException(Err.CRM008 + " (Product name is required)");
                if (string.IsNullOrWhiteSpace(target.GetAttributeValue<string>(E.Prod_Description)))
                    throw new InvalidPluginExecutionException(Err.CRM008 + " (Product description is required)");

                var sku = target.GetAttributeValue<string>(E.Prod_SKU);
                ValidationService.ValidateSkuFormat(sku, Err.CRM008);
                target[E.Prod_SKU] = sku.Trim();

                ValidateProductPriceAndCurrency(svc, target);
                return;
            }

            if (ctx.MessageName == "Update")
            {
                var target = (Entity)ctx.InputParameters["Target"];

                if (target.Contains(E.Prod_Name) && string.IsNullOrWhiteSpace(target.GetAttributeValue<string>(E.Prod_Name)))
                    throw new InvalidPluginExecutionException(Err.CRM008 + " (Product name cannot be cleared)");
                if (target.Contains(E.Prod_Description) && string.IsNullOrWhiteSpace(target.GetAttributeValue<string>(E.Prod_Description)))
                    throw new InvalidPluginExecutionException(Err.CRM008 + " (Product description cannot be cleared)");

                if (target.Contains(E.Prod_SKU))
                {
                    var newSkuRaw = target.GetAttributeValue<string>(E.Prod_SKU);
                    ValidationService.ValidateSkuFormat(newSkuRaw, Err.CRM008);
                    var newSku = newSkuRaw.Trim();
                    target[E.Prod_SKU] = newSku;

                    var pre = EntityExtensions.GetPreImageOrRetrieve(ctx, svc, E.Product, target.Id, E.Prod_SKU);
                    var existingSku = pre.GetAttributeValue<string>(E.Prod_SKU);
                    if (!string.Equals(existingSku, newSku, StringComparison.Ordinal))
                    {
                        if (IsProductInUse(svc, target.Id))
                            throw new InvalidPluginExecutionException(Err.CRM017);
                    }
                }

                ValidateProductPriceAndCurrency(svc, target);
            }
        }

        private static void ValidateProductPriceAndCurrency(IOrganizationService svc, Entity target)
        {
            if (target.Contains(E.TransactionCurrencyId))
                ValidationService.ValidateBaseCurrency(
                    svc, target.GetAttributeValue<EntityReference>(E.TransactionCurrencyId), Err.CRM008);

            if (target.Contains(E.Prod_UnitPrice))
                ValidationService.ValidateProductPrice(target.GetAttributeValue<Money>(E.Prod_UnitPrice));
        }

        private static bool HasActiveRecord(IOrganizationService svc, string entityName, string lookupField, Guid targetId)
        {
            var q = new QueryExpression(entityName)
            {
                ColumnSet = new ColumnSet(false),
                Criteria =
                {
                    Conditions =
                    {
                        new ConditionExpression(lookupField, ConditionOperator.Equal, targetId),
                        new ConditionExpression(E.StateCode, ConditionOperator.Equal, SC.Active)
                    }
                },
                TopCount = 1
            };
            return svc.RetrieveMultiple(q).Entities.Count > 0;
        }

        private static bool IsProductInUse(IOrganizationService svc, Guid productId)
        {
            var q = new QueryExpression(E.OpportunityLine)
            {
                ColumnSet = new ColumnSet(false),
                Criteria =
                {
                    Conditions =
                    {
                        new ConditionExpression(E.Line_Product, ConditionOperator.Equal, productId)
                    }
                },
                TopCount = 1
            };
            return svc.RetrieveMultiple(q).Entities.Count > 0;
        }
    }
}
