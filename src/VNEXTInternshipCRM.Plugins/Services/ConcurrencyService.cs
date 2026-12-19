using System;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;
using VNEXTInternshipCRM.Plugins.Helpers;

namespace VNEXTInternshipCRM.Plugins.Services
{
    /// <summary>
    /// EXT02 — RowVersion-based concurrency. Compare-and-bump vn_commandsequence.
    /// </summary>
    public static class ConcurrencyService
    {
        private const int ErrorCodeConcurrencyVersionMismatch = -2147088254; // 0x80060882
        private const int ErrorCodeConcurrencyVersionNotProvided = -2147088253; // 0x80060883

        /// <summary>
        /// Verifies a Lead's last-read RowVersion matches current server state without bumping sequence (§7.1).
        /// Throws CRM021 if missing or stale.
        /// </summary>
        public static void VerifyRowVersion(Entity currentRecord, string expectedRowVersion)
        {
            var normalised = PluginBase.NormalizeRowVersion(expectedRowVersion);
            if (string.IsNullOrWhiteSpace(normalised))
                throw new InvalidPluginExecutionException(Err.CRM021 + " (RowVersion not supplied)");

            var currentVersion = currentRecord.RowVersion;
            if (!string.Equals(currentVersion, normalised, StringComparison.Ordinal))
                throw new InvalidPluginExecutionException(Err.CRM021);
        }

        /// <summary>
        /// Retrieves the Opportunity, compares RowVersion with the supplied value,
        /// and conditionally increments vn_commandsequence using Entity.RowVersion.
        /// Throws CRM021 if the RowVersion is omitted or stale, or CRM006 if closed.
        /// Returns the new CommandSequence value.
        /// </summary>
        public static int CompareAndBump(
            IOrganizationService service,
            EntityReference opportunityRef,
            string expectedRowVersion,
            ITracingService trace)
        {
            var normalised = PluginBase.NormalizeRowVersion(expectedRowVersion);
            if (string.IsNullOrWhiteSpace(normalised))
                throw new InvalidPluginExecutionException(Err.CRM021 + " (RowVersion not supplied)");

            var cols = new ColumnSet(E.Opp_CommandSequence, E.StateCode, E.StatusCode);
            Entity current;
            try
            {
                current = service.Retrieve(E.Opportunity, opportunityRef.Id, cols);
            }
            catch (Exception ex)
            {
                throw new InvalidPluginExecutionException(
                    $"CRM021: Could not retrieve Opportunity for concurrency check: {ex.Message}", ex);
            }

            var stateCode = current.GetAttributeValue<OptionSetValue>(E.StateCode)?.Value ?? -1;
            if (stateCode != SC.Active)
                throw new InvalidPluginExecutionException(Err.CRM006 + " (Opportunity is closed)");

            var currentSeq = current.GetAttributeValue<int>(E.Opp_CommandSequence);
            var newSeq = currentSeq + 1;

            // Dataverse IfRowVersionMatches checks Entity.RowVersion property (NOT Attributes["rowversion"])
            var update = new Entity(E.Opportunity, opportunityRef.Id)
            {
                RowVersion = normalised,
                [E.Opp_CommandSequence] = newSeq
            };

            try
            {
                var req = new UpdateRequest
                {
                    Target = update,
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                };
                service.Execute(req);
            }
            catch (FaultException<OrganizationServiceFault> fex) when (
                fex.Detail != null && (
                    fex.Detail.ErrorCode == ErrorCodeConcurrencyVersionMismatch ||
                    fex.Detail.ErrorCode == ErrorCodeConcurrencyVersionNotProvided))
            {
                throw new InvalidPluginExecutionException(Err.CRM021);
            }
            catch (Exception ex) when (
                ex.Message.IndexOf("ConcurrencyVersionMismatch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                ex.Message.IndexOf("0x80060882", StringComparison.OrdinalIgnoreCase) >= 0 ||
                ex.Message.IndexOf("rowversion", StringComparison.OrdinalIgnoreCase) >= 0 ||
                ex.Message.IndexOf("version of the existing record", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new InvalidPluginExecutionException(Err.CRM021);
            }

            trace.Trace($"[Concurrency] CommandSequence bumped {currentSeq} -> {newSeq}");
            return newSeq;
        }
    }
}
