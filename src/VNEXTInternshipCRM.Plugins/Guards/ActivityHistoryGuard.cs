using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using VNEXTInternshipCRM.Plugins.Constants;
using VNEXTInternshipCRM.Plugins.Helpers;

namespace VNEXTInternshipCRM.Plugins.Guards
{
    /// <summary>
    /// PL03 — ActivityHistoryGuard
    /// Protects completed/cancelled Task and PhoneCall history, validates Regarding targets,
    /// activity parties, Scheduled Start/End ordering, and generated Task vn_automationkey (BR26, BR27, DM12).
    ///
    /// Register Pre-Validation, Synchronous on:
    /// - task: Create, Update, Delete, SetState
    /// - phonecall: Create, Update, Delete, SetState
    /// </summary>
    public class ActivityHistoryGuard : PluginBase
    {
        private const int ActivityOpen = 0;

        private static readonly string[] AllowedRegardingEntities =
        {
            E.Lead, E.Opportunity, E.Account, E.Contact
        };

        protected override void Execute(
            IPluginExecutionContext context,
            IOrganizationService service,
            IOrganizationServiceFactory factory,
            ITracingService trace,
            string correlationId)
        {
            var message = context.MessageName;
            var entity  = context.PrimaryEntityName;

            trace.Trace($"[PL03] Entity={entity} Message={message}");

            if (message == "Delete")
                throw new InvalidPluginExecutionException(Err.CRM015 + " (Activity records cannot be deleted)");

            if (message == "Create")
            {
                var target = (Entity)context.InputParameters["Target"];
                ValidateActivityInputs(entity, target, null);
                return;
            }

            if (message == "SetState" || message == "SetStateDynamicEntity")
            {
                var id = context.InputParameters.Contains("EntityMoniker") && context.InputParameters["EntityMoniker"] is EntityReference er
                    ? er.Id
                    : context.PrimaryEntityId;

                var pre = service.Retrieve(entity, id, new Microsoft.Xrm.Sdk.Query.ColumnSet(E.StateCode));
                var currentState = pre.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value ?? ActivityOpen;

                if (currentState != ActivityOpen)
                    throw new InvalidPluginExecutionException(Err.CRM015);
                return;
            }

            if (message == "Update")
            {
                var target = (Entity)context.InputParameters["Target"];
                var cols = entity == E.Task
                    ? new[] { E.StateCode, E.Task_AutomationKey, E.Act_ScheduledStart, E.Act_ScheduledEnd, E.Task_Regarding }
                    : new[] { E.StateCode, E.Act_ScheduledStart, E.Act_ScheduledEnd, E.Task_Regarding };

                var pre = EntityExtensions.GetPreImageOrRetrieve(context, service, entity, target.Id, cols);

                var currentState = pre.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value ?? ActivityOpen;
                if (currentState != ActivityOpen)
                    throw new InvalidPluginExecutionException(Err.CRM015);

                // Protect Task automation key from being altered or cleared once populated
                if (entity == E.Task && target.Contains(E.Task_AutomationKey))
                {
                    var existingKey = pre.GetAttributeValue<string>(E.Task_AutomationKey);
                    var newKey = target.GetAttributeValue<string>(E.Task_AutomationKey);
                    if (!string.IsNullOrWhiteSpace(existingKey) &&
                        !string.Equals(existingKey, newKey, StringComparison.Ordinal))
                    {
                        throw new InvalidPluginExecutionException(
                            "CRM015: The automation key of a generated Task cannot be modified.");
                    }
                }

                ValidateActivityInputs(entity, target, pre);
            }
        }

        private static void ValidateActivityInputs(string entity, Entity target, Entity pre)
        {
            if (target.Contains(E.Task_Regarding))
            {
                var regarding = target.GetAttributeValue<EntityReference>(E.Task_Regarding);
                if (regarding != null && !AllowedRegardingEntities.Contains(regarding.LogicalName))
                    throw new InvalidPluginExecutionException(
                        Err.CRM016 + $" (Regarding target '{regarding.LogicalName}' is not permitted; use Lead, Opportunity, Account, or Contact)");
            }

            var start = EntityExtensions.GetEffective<DateTime?>(target, pre, E.Act_ScheduledStart);
            var end   = EntityExtensions.GetEffective<DateTime?>(target, pre, E.Act_ScheduledEnd);
            if (start.HasValue && end.HasValue && start.Value > end.Value)
                throw new InvalidPluginExecutionException(
                    Err.CRM016 + " (Scheduled Start cannot be later than Scheduled End)");

            if (entity == E.PhoneCall)
            {
                ValidatePhoneCallParties(target, E.Phone_From);
                ValidatePhoneCallParties(target, E.Phone_To);
            }
        }

        private static void ValidatePhoneCallParties(Entity target, string partyField)
        {
            if (!target.Contains(partyField)) return;
            var parties = target.GetAttributeValue<EntityCollection>(partyField);
            if (parties == null || parties.Entities == null) return;

            foreach (var party in parties.Entities)
            {
                var partyId = party.GetAttributeValue<EntityReference>("partyid");
                if (partyId != null && partyId.LogicalName == E.Lead)
                {
                    throw new InvalidPluginExecutionException(
                        Err.CRM016 + " (Custom vn_lead cannot be used as a PhoneCall ActivityParty; use Regarding or supported User/Contact/Account)");
                }
            }
        }
    }
}
