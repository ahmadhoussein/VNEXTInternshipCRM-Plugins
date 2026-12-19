using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;

namespace VNEXTInternshipCRM.Plugins.Services
{
    /// <summary>
    /// SR03 — Scoped internal writer resolver (§6.1–§6.2).
    /// Resolves the preconfigured, enabled least-privilege Dataverse service user from
    /// environment variable 'vn_InternalWriterId' using IOrganizationServiceFactory.CreateOrganizationService(userId).
    /// Never uses CreateOrganizationService(null) / unrestricted SYSTEM.
    /// </summary>
    public static class InternalWriterService
    {
        public const string EnvVarInternalWriterId = "vn_InternalWriterId";

        /// <summary>
        /// Returns an IOrganizationService for the configured internal writer if 'vn_InternalWriterId' is set,
        /// or null if the environment variable has not been provisioned yet.
        /// Throws safely if configured to an invalid or disabled SystemUser (§6.1).
        /// </summary>
        public static IOrganizationService TryGetConfiguredWriter(
            IOrganizationService callerService,
            IOrganizationServiceFactory factory,
            ITracingService trace)
        {
            var raw = ValidationService.GetEnvironmentVariableRaw(callerService, EnvVarInternalWriterId);
            if (string.IsNullOrWhiteSpace(raw)) return null;

            Guid writerUserId;
            if (!Guid.TryParse(raw.Trim(), out writerUserId) || writerUserId == Guid.Empty)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + $" (Invalid GUID configured in '{EnvVarInternalWriterId}')");

            Entity writerUser;
            try
            {
                writerUser = callerService.Retrieve(E.SystemUser, writerUserId, new ColumnSet("isdisabled"));
            }
            catch (Exception ex)
            {
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + $" (Configured internal writer user '{writerUserId}' is not accessible: {ex.Message})");
            }

            if (writerUser.GetAttributeValue<bool>("isdisabled"))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + $" (Configured internal writer user '{writerUserId}' is disabled)");

            trace.Trace($"[SR03] Using scoped internal writer SystemUser={writerUserId}");
            return factory.CreateOrganizationService(writerUserId);
        }

        /// <summary>
        /// Requires that 'vn_InternalWriterId' is configured to an enabled SystemUser and returns its service.
        /// Fails safely with CRM013 when configuration is unavailable (§6.1).
        /// </summary>
        public static IOrganizationService RequireConfiguredWriter(
            IOrganizationService callerService,
            IOrganizationServiceFactory factory,
            ITracingService trace)
        {
            var writer = TryGetConfiguredWriter(callerService, factory, trace);
            if (writer == null)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + $" (Scoped internal writer environment variable '{EnvVarInternalWriterId}' is not configured)");

            return writer;
        }
    }
}
