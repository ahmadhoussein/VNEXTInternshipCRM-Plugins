using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;

namespace VNEXTInternshipCRM.Plugins.Services
{
    /// <summary>
    /// SR01–SR05 &amp; EXT04 security, role, Worker identity, and native Manager resolution helpers (§6.1–§6.2, §7.4).
    /// </summary>
    public static class SecurityService
    {
        public const string EnvVarAutomationWorkerId = "vn_AutomationWorkerId";

        public static readonly string[] SalesManagerRoleNames =
        {
            "VN Sales Manager",
            "Sales Manager"
        };

        public static readonly string[] SalesAdminRoleNames =
        {
            "VN Sales Administrator",
            "Sales Administrator"
        };

        /// <summary>
        /// Resolves and verifies the configured automation Worker SystemUser GUID from 'vn_AutomationWorkerId'.
        /// Fails safely with CRM013 if missing, invalid, inaccessible, or disabled (§6.1 SR03).
        /// </summary>
        public static Guid RequireAutomationWorkerId(IOrganizationService svc)
        {
            var raw = ValidationService.GetEnvironmentVariableRaw(svc, EnvVarAutomationWorkerId);
            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + $" (Environment variable '{EnvVarAutomationWorkerId}' is not configured)");

            Guid workerId;
            if (!Guid.TryParse(raw.Trim(), out workerId) || workerId == Guid.Empty)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + $" (Invalid GUID configured in '{EnvVarAutomationWorkerId}')");

            Entity worker;
            try
            {
                worker = svc.Retrieve(E.SystemUser, workerId, new ColumnSet(E.SysUser_IsDisabled));
            }
            catch (Exception ex)
            {
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + $" (Configured automation Worker '{workerId}' is not accessible: {ex.Message})");
            }

            if (worker.GetAttributeValue<bool>(E.SysUser_IsDisabled))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + $" (Configured automation Worker '{workerId}' is disabled)");

            return workerId;
        }

        /// <summary>
        /// Returns true when 'vn_AutomationWorkerId' is configured and matches the given userId.
        /// Used to reject Worker attempts on interactive business operations (Submit/Cancel).
        /// </summary>
        public static bool IsConfiguredWorker(IOrganizationService svc, Guid userId)
        {
            var raw = ValidationService.GetEnvironmentVariableRaw(svc, EnvVarAutomationWorkerId);
            Guid workerId;
            return !string.IsNullOrWhiteSpace(raw) &&
                   Guid.TryParse(raw.Trim(), out workerId) &&
                   workerId != Guid.Empty &&
                   workerId == userId;
        }

        /// <summary>
        /// Checks whether the given SystemUser holds at least one of the allowed security role names.
        /// </summary>
        public static bool UserHasAnyRole(IOrganizationService svc, Guid userId, params string[] allowedRoleNames)
        {
            if (userId == Guid.Empty || allowedRoleNames == null || allowedRoleNames.Length == 0)
                return false;

            var q = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet(E.Role_Name),
                LinkEntities =
                {
                    new LinkEntity("role", "systemuserroles", "roleid", "roleid", JoinOperator.Inner)
                    {
                        LinkCriteria = new FilterExpression
                        {
                            Conditions =
                            {
                                new ConditionExpression("systemuserid", ConditionOperator.Equal, userId)
                            }
                        }
                    }
                }
            };

            var roles = svc.RetrieveMultiple(q).Entities;
            foreach (var role in roles)
            {
                var name = (role.GetAttributeValue<string>(E.Role_Name) ?? string.Empty).Trim();
                if (allowedRoleNames.Any(allowed => string.Equals(name, allowed, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Verifies effective Dataverse access rights for a specific principal on a specific record.
        /// </summary>
        public static bool HasRecordAccess(
            IOrganizationService svc,
            Guid userId,
            EntityReference targetRef,
            AccessRights requiredRights)
        {
            try
            {
                var resp = (RetrievePrincipalAccessResponse)svc.Execute(new RetrievePrincipalAccessRequest
                {
                    Principal = new EntityReference(E.SystemUser, userId),
                    Target = targetRef
                });
                return (resp.AccessRights & requiredRights) == requiredRights;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// R-01: Resolves the deal owner's native Manager (systemuser.parentsystemuserid) at Submit,
        /// verifying enabled state, same sales BU, distinct from owner, Sales Manager role, and Opportunity Read.
        /// </summary>
        public static EntityReference ResolveAndValidateNativeManager(
            IOrganizationService lookupSvc,
            Guid dealOwnerId,
            Guid? oppBuId,
            Guid opportunityId)
        {
            var owner = RetrieveActiveUser(lookupSvc, dealOwnerId, "Deal owner");
            var ownerBu = owner.GetAttributeValue<EntityReference>(E.SysUser_BusinessUnit);
            if (ownerBu == null)
                throw new InvalidPluginExecutionException(Err.CRM013 + " (Deal owner has no assigned Business Unit)");

            if (oppBuId.HasValue && ownerBu.Id != oppBuId.Value)
                throw new InvalidPluginExecutionException(Err.CRM013 + " (Deal owner Business Unit does not match Opportunity Business Unit)");

            var managerRef = owner.GetAttributeValue<EntityReference>(E.SysUser_Manager);
            if (managerRef == null || managerRef.Id == Guid.Empty)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Deal owner does not have a configured native Manager for approval routing)");

            ValidateManagerUser(lookupSvc, dealOwnerId, ownerBu.Id, opportunityId, managerRef.Id);
            return new EntityReference(E.SystemUser, managerRef.Id);
        }

        /// <summary>
        /// Verifies an immutable Request approver snapshot against a real Manager user and (for RecordDecision)
        /// verifies the responding Entra ID matches that exact Manager's Dataverse Entra Object ID.
        /// </summary>
        public static EntityReference ValidateApprovedResponderAndManager(
            IOrganizationService lookupSvc,
            Guid dealOwnerId,
            Guid? oppBuId,
            Guid opportunityId,
            Guid approverUserId,
            Guid? expectedResponderEntraId)
        {
            var owner = RetrieveActiveUser(lookupSvc, dealOwnerId, "Deal owner");
            var ownerBu = owner.GetAttributeValue<EntityReference>(E.SysUser_BusinessUnit);
            if (ownerBu == null)
                throw new InvalidPluginExecutionException(Err.CRM013 + " (Deal owner has no assigned Business Unit)");

            if (oppBuId.HasValue && ownerBu.Id != oppBuId.Value)
                throw new InvalidPluginExecutionException(Err.CRM013 + " (Deal owner Business Unit mismatch)");

            var manager = ValidateManagerUser(lookupSvc, dealOwnerId, ownerBu.Id, opportunityId, approverUserId);

            if (expectedResponderEntraId.HasValue)
            {
                var mgrEntra = manager.GetAttributeValue<Guid?>(E.SysUser_EntraId);
                if (!mgrEntra.HasValue || mgrEntra.Value == Guid.Empty || mgrEntra.Value != expectedResponderEntraId.Value)
                {
                    throw new InvalidPluginExecutionException(
                        Err.CRM013 + " (Responder Entra ID does not match the Request's resolved Manager identity)");
                }
            }

            return new EntityReference(E.SystemUser, manager.Id);
        }

        private static Entity RetrieveActiveUser(IOrganizationService svc, Guid userId, string label)
        {
            Entity user;
            try
            {
                user = svc.Retrieve(E.SystemUser, userId, new ColumnSet(
                    E.SysUser_IsDisabled, E.SysUser_BusinessUnit,
                    E.SysUser_Manager, E.SysUser_EntraId, E.SysUser_FullName));
            }
            catch (Exception ex)
            {
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + $" ({label} '{userId}' could not be retrieved: {ex.Message})");
            }

            if (user.GetAttributeValue<bool>(E.SysUser_IsDisabled))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + $" ({label} '{userId}' is disabled)");

            return user;
        }

        private static Entity ValidateManagerUser(
            IOrganizationService lookupSvc,
            Guid dealOwnerId,
            Guid ownerBuId,
            Guid opportunityId,
            Guid managerId)
        {
            if (managerId == dealOwnerId)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (A deal owner cannot approve their own Opportunity)");

            var manager = RetrieveActiveUser(lookupSvc, managerId, "Resolved Manager");
            var mgrBu = manager.GetAttributeValue<EntityReference>(E.SysUser_BusinessUnit);
            if (mgrBu == null || mgrBu.Id != ownerBuId)
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Resolved Manager must belong to the same Business Unit as the deal owner)");

            if (!UserHasAnyRole(lookupSvc, managerId, SalesManagerRoleNames))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Resolved Manager does not hold the Sales Manager role)");

            var oppRef = new EntityReference(E.Opportunity, opportunityId);
            if (!HasRecordAccess(lookupSvc, managerId, oppRef, AccessRights.ReadAccess))
                throw new InvalidPluginExecutionException(
                    Err.CRM013 + " (Resolved Manager does not have Read access to the Opportunity)");

            return manager;
        }
    }
}
