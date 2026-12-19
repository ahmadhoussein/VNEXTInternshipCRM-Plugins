using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;

namespace VNEXTInternshipCRM.Plugins.Helpers
{
    /// <summary>
    /// Shared helpers for reading effective attribute values (Target merged over PreImage)
    /// and retrieving fallback PreImages when step image metadata is absent.
    /// </summary>
    public static class EntityExtensions
    {
        public static Entity GetPreImageOrRetrieve(
            IPluginExecutionContext ctx,
            IOrganizationService svc,
            string entityName,
            Guid recordId,
            params string[] columns)
        {
            if (ctx.PreEntityImages != null && ctx.PreEntityImages.Contains("PreImage"))
            {
                var img = ctx.PreEntityImages["PreImage"];
                if (img != null) return img;
            }
            return svc.Retrieve(entityName, recordId, new ColumnSet(columns));
        }

        public static T GetEffective<T>(Entity target, Entity preImage, string field)
        {
            if (target != null && target.Contains(field))
                return target.GetAttributeValue<T>(field);
            if (preImage != null && preImage.Contains(field))
                return preImage.GetAttributeValue<T>(field);
            return default(T);
        }

        public static int? GetEffectiveOptionSet(Entity target, Entity preImage, string field)
        {
            var val = GetEffective<OptionSetValue>(target, preImage, field);
            return val == null ? (int?)null : val.Value;
        }

        public static bool IsStateChangeTo(IPluginExecutionContext ctx, out Guid recordId, out int? newState)
        {
            recordId = Guid.Empty;
            newState = null;

            if (ctx.MessageName == "SetState" || ctx.MessageName == "SetStateDynamicEntity")
            {
                if (ctx.InputParameters.Contains("EntityMoniker") &&
                    ctx.InputParameters["EntityMoniker"] is EntityReference er)
                {
                    recordId = er.Id;
                }
                else
                {
                    recordId = ctx.PrimaryEntityId;
                }

                if (ctx.InputParameters.Contains("State") &&
                    ctx.InputParameters["State"] is OptionSetValue st)
                {
                    newState = st.Value;
                }
                return true;
            }

            if (ctx.MessageName == "Update" &&
                ctx.InputParameters.Contains("Target") &&
                ctx.InputParameters["Target"] is Entity target)
            {
                recordId = target.Id;
                if (target.Contains(E.StateCode))
                {
                    var st = target.GetAttributeValue<OptionSetValue>(E.StateCode);
                    if (st != null) newState = st.Value;
                    return true;
                }
            }

            return false;
        }
    }
}
