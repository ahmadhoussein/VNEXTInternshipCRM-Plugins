using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using VNEXTInternshipCRM.Plugins.Constants;

namespace VNEXTInternshipCRM.Plugins.Helpers
{
    /// <summary>
    /// Abstract base class for all VNEXT CRM plug-ins.
    /// Handles context extraction, service creation, typed parameters, correlation IDs,
    /// and trusted Custom API origin verification.
    /// </summary>
    public abstract class PluginBase : IPlugin
    {
        public void Execute(IServiceProvider serviceProvider)
        {
            var context        = (IPluginExecutionContext)serviceProvider.GetService(typeof(IPluginExecutionContext));
            var factory        = (IOrganizationServiceFactory)serviceProvider.GetService(typeof(IOrganizationServiceFactory));
            var tracingService = (ITracingService)serviceProvider.GetService(typeof(ITracingService));

            // Service running as the CALLING user (not SYSTEM) for proper security checks
            var service = factory.CreateOrganizationService(context.UserId);

            var correlationId = Guid.NewGuid().ToString("N").Substring(0, 8).ToUpper();
            tracingService.Trace($"[VNEXT] Plugin={GetType().Name} Message={context.MessageName} " +
                                 $"Entity={context.PrimaryEntityName} Depth={context.Depth} " +
                                 $"User={context.UserId} Initiating={context.InitiatingUserId} CorrelationId={correlationId}");

            try
            {
                Execute(context, service, factory, tracingService, correlationId);
            }
            catch (InvalidPluginExecutionException)
            {
                throw; // already formatted — rethrow as-is
            }
            catch (Exception ex)
            {
                tracingService.Trace($"[VNEXT] Unhandled exception (CorrelationId={correlationId}): {ex}");
                throw new InvalidPluginExecutionException(
                    $"An unexpected error occurred (CorrelationId: {correlationId}). " +
                    $"Please contact your administrator.", ex);
            }
        }

        /// <summary>
        /// Override in each plug-in. Throw InvalidPluginExecutionException on business rule violations.
        /// </summary>
        protected abstract void Execute(
            IPluginExecutionContext context,
            IOrganizationService service,
            IOrganizationServiceFactory factory,
            ITracingService tracingService,
            string correlationId);

        // ── Transaction & Parameter Helpers ───────────────────────────

        /// <summary>
        /// Enforces §7.0: protected Custom API mutations require synchronous transactional execution.
        /// </summary>
        protected static void RequireSynchronousTransaction(IPluginExecutionContext ctx)
        {
            if (ctx.Mode != 0 || !ctx.IsInTransaction)
                throw new InvalidPluginExecutionException(
                    Err.CRM006 + " (Protected operation must execute in a synchronous database transaction)");
        }

        protected static T GetInput<T>(IPluginExecutionContext ctx, string key, bool required = true)
        {
            if (ctx.InputParameters.Contains(key) && ctx.InputParameters[key] is T val)
                return val;
            if (required)
                throw new InvalidPluginExecutionException($"Missing required input parameter: {key}");
            return default(T);
        }

        protected static string GetStringInput(IPluginExecutionContext ctx, string key, bool required = true)
        {
            var raw = GetInput<string>(ctx, key, required);
            return raw == null ? string.Empty : raw.Trim();
        }

        /// <summary>
        /// Reads an optional Dataverse Guid Custom API parameter cleanly; treats Guid.Empty
        /// (which Dataverse OData v4 injects when an optional Edm.Guid parameter is omitted) as null,
        /// while rejecting malformed non-empty GUID strings (§7.1, §7.3).
        /// </summary>
        protected static Guid? GetOptionalGuidInput(IPluginExecutionContext ctx, string key, string errorPrefix)
        {
            if (!ctx.InputParameters.Contains(key) || ctx.InputParameters[key] == null)
                return null;

            var raw = ctx.InputParameters[key];
            if (raw is Guid g)
            {
                return g == Guid.Empty ? (Guid?)null : g;
            }

            if (raw is string s)
            {
                if (string.IsNullOrWhiteSpace(s)) return null;
                Guid parsed;
                if (!Guid.TryParse(s.Trim(), out parsed))
                    throw new InvalidPluginExecutionException(errorPrefix + $" (Invalid GUID supplied for {key})");
                return parsed == Guid.Empty ? (Guid?)null : parsed;
            }

            throw new InvalidPluginExecutionException(errorPrefix + $" (Expected GUID parameter for {key})");
        }

        protected static Guid GetRequiredGuidInput(IPluginExecutionContext ctx, string key, string errorPrefix)
        {
            var val = GetOptionalGuidInput(ctx, key, errorPrefix);
            if (!val.HasValue)
                throw new InvalidPluginExecutionException(errorPrefix + $" (Missing required GUID parameter: {key})");
            return val.Value;
        }

        protected static decimal GetDecimalInput(IPluginExecutionContext ctx, string key, string errorPrefix)
        {
            if (!ctx.InputParameters.Contains(key) || ctx.InputParameters[key] == null)
                throw new InvalidPluginExecutionException(errorPrefix + $" (Missing required decimal parameter: {key})");

            var raw = ctx.InputParameters[key];
            if (raw is decimal dec) return dec;
            if (raw is int i) return i;
            if (raw is double d) return Convert.ToDecimal(d);
            if (raw is string s && decimal.TryParse(s.Trim(), out var parsed)) return parsed;

            throw new InvalidPluginExecutionException(errorPrefix + $" (Invalid decimal value for {key})");
        }

        public static string NormalizeRowVersion(string rawRowVersion)
        {
            if (string.IsNullOrWhiteSpace(rawRowVersion)) return string.Empty;
            var normalized = rawRowVersion.Trim();
            if (normalized.StartsWith("W/\"") && normalized.EndsWith("\"") && normalized.Length >= 4)
                normalized = normalized.Substring(3, normalized.Length - 4);
            return normalized;
        }

        protected static void SetOutput(IPluginExecutionContext ctx, string key, object value)
        {
            ctx.OutputParameters[key] = value;
        }

        /// <summary>
        /// Verifies whether this plug-in execution is nested inside an active synchronous
        /// trusted VNEXT Custom API whose bound entity matches (EXT03 / §6.2).
        /// </summary>
        protected static bool IsCalledFromTrustedApi(
            IPluginExecutionContext context,
            string[] allowedApiMessages = null,
            Guid? expectedBoundParentId = null)
        {
            var parent = context.ParentContext;
            while (parent != null)
            {
                var msg = parent.MessageName;
                var isKnownApi =
                    msg == E.Api_QualifyLead ||
                    msg == E.Api_TransitionOpportunity ||
                    msg == E.Api_EditOpportunityLine ||
                    msg == E.Api_ManageDealApproval;

                if (isKnownApi && parent.IsInTransaction && parent.Mode == 0 &&
                    parent.InitiatingUserId == context.InitiatingUserId)
                {
                    if (allowedApiMessages != null && !allowedApiMessages.Contains(msg))
                    {
                        parent = parent.ParentContext;
                        continue;
                    }

                    // Validate expected bound parent entity matches API contract
                    var expectedEntity = msg == E.Api_QualifyLead ? E.Lead : E.Opportunity;
                    if (parent.PrimaryEntityName != expectedEntity)
                    {
                        parent = parent.ParentContext;
                        continue;
                    }

                    if (expectedBoundParentId.HasValue)
                    {
                        Guid parentBoundId = parent.PrimaryEntityId;
                        if (parentBoundId == Guid.Empty &&
                            parent.InputParameters.Contains("Target") &&
                            parent.InputParameters["Target"] is EntityReference parentRef)
                        {
                            parentBoundId = parentRef.Id;
                        }

                        if (parentBoundId != expectedBoundParentId.Value)
                        {
                            parent = parent.ParentContext;
                            continue;
                        }
                    }

                    return true;
                }

                parent = parent.ParentContext;
            }
            return false;
        }
    }
}
