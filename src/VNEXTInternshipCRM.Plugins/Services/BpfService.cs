using System;
using System.Collections.Generic;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;

namespace VNEXTInternshipCRM.Plugins.Services
{
    /// <summary>
    /// Synchronizes server-owned Opportunity stages with the activated Business Process Flow
    /// instance in the same synchronous transaction (§6.2 F-02, §6.3, §7.1–7.2).
    /// </summary>
    public static class BpfService
    {
        private const int WorkflowCategoryBpf = 4;
        private const int WorkflowStateActivated = 1;

        public static string StageNameFor(int stageValue)
        {
            switch (stageValue)
            {
                case SC.Stage_Qualify: return "Qualify";
                case SC.Stage_Develop: return "Develop";
                case SC.Stage_Propose: return "Propose";
                case SC.Stage_Close:   return "Close";
                default:               return string.Empty;
            }
        }

        /// <summary>
        /// Checks whether an entity logical name is the generated active Opportunity BPF instance table.
        /// Used by PL02 SalesGuard to block direct user/BPF writes on the BPF surface (§6.2 F-02).
        /// </summary>
        public static bool IsOpportunityBpfEntity(IOrganizationService svc, string entityLogicalName)
        {
            if (string.IsNullOrWhiteSpace(entityLogicalName)) return false;

            var wfQuery = new QueryExpression("workflow")
            {
                ColumnSet = new ColumnSet("uniquename"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("primaryentity", ConditionOperator.Equal, E.Opportunity),
                        new ConditionExpression("category", ConditionOperator.Equal, WorkflowCategoryBpf),
                        new ConditionExpression("statecode", ConditionOperator.Equal, WorkflowStateActivated),
                        new ConditionExpression("uniquename", ConditionOperator.Equal, entityLogicalName)
                    }
                },
                TopCount = 1
            };
            return svc.RetrieveMultiple(wfQuery).Entities.Count > 0;
        }

        /// <summary>
        /// Looks up the single active Opportunity BPF definition and mirrors the target stage
        /// onto the Opportunity's BPF instance (creating it if missing at qualification).
        /// Uses scoped internal writer when configured (§6.2 F-02). Any failure while an active BPF
        /// exists throws so the synchronous transaction rolls back cleanly.
        /// </summary>
        public static void MirrorOpportunityStage(
            IOrganizationService callerService,
            IOrganizationService writerService,
            Guid opportunityId,
            int targetStageValue,
            ITracingService trace)
        {
            var stageName = StageNameFor(targetStageValue);
            if (string.IsNullOrEmpty(stageName)) return;

            var effectiveWriter = writerService ?? callerService;

            var wfQuery = new QueryExpression("workflow")
            {
                ColumnSet = new ColumnSet("workflowid", "uniquename", "name"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("primaryentity", ConditionOperator.Equal, E.Opportunity),
                        new ConditionExpression("category", ConditionOperator.Equal, WorkflowCategoryBpf),
                        new ConditionExpression("statecode", ConditionOperator.Equal, WorkflowStateActivated)
                    }
                },
                TopCount = 2
            };

            var workflows = callerService.RetrieveMultiple(wfQuery).Entities;
            if (workflows.Count == 0)
            {
                trace.Trace("[BPF] No active BPF defined for vn_opportunity yet — skipping mirror");
                return;
            }

            if (workflows.Count > 1)
                throw new InvalidPluginExecutionException(
                    "CRM006: Multiple active Opportunity BPFs found; UX11 allows only one.");

            var wf = workflows[0];
            var bpfEntityName = wf.GetAttributeValue<string>("uniquename");
            if (string.IsNullOrWhiteSpace(bpfEntityName))
                throw new InvalidPluginExecutionException("CRM006: Active Opportunity BPF missing generated uniquename.");

            var stageQuery = new QueryExpression("processstage")
            {
                ColumnSet = new ColumnSet("processstageid", "stagename"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("processid", ConditionOperator.Equal, wf.Id)
                    }
                }
            };

            var stages = callerService.RetrieveMultiple(stageQuery).Entities;
            Guid? targetStageId = null;
            foreach (var st in stages)
            {
                var name = st.GetAttributeValue<string>("stagename") ?? string.Empty;
                if (string.Equals(name, stageName, StringComparison.OrdinalIgnoreCase))
                {
                    targetStageId = st.Id;
                    break;
                }
            }
            if (!targetStageId.HasValue)
            {
                foreach (var st in stages)
                {
                    var name = st.GetAttributeValue<string>("stagename") ?? string.Empty;
                    if (name.IndexOf(stageName, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        targetStageId = st.Id;
                        break;
                    }
                }
            }

            if (!targetStageId.HasValue)
                throw new InvalidPluginExecutionException(
                    $"CRM006: Active BPF '{bpfEntityName}' does not contain stage '{stageName}'.");

            var bpfLookupField = "bpf_" + E.Opportunity + "id";
            var instanceQuery = new QueryExpression(bpfEntityName)
            {
                ColumnSet = new ColumnSet("activestageid", "traversedpath"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression(bpfLookupField, ConditionOperator.Equal, opportunityId)
                    }
                }
            };

            var instances = effectiveWriter.RetrieveMultiple(instanceQuery).Entities;
            if (instances.Count == 0)
            {
                var newInstance = new Entity(bpfEntityName)
                {
                    [bpfLookupField]  = new EntityReference(E.Opportunity, opportunityId),
                    ["activestageid"] = new EntityReference("processstage", targetStageId.Value),
                    ["traversedpath"] = targetStageId.Value.ToString()
                };
                effectiveWriter.Create(newInstance);
                trace.Trace($"[BPF] Created instance in '{bpfEntityName}' at stage '{stageName}'");
                return;
            }

            if (instances.Count > 1)
                throw new InvalidPluginExecutionException(
                    "CRM006: Duplicate BPF instances detected for Opportunity.");

            var existing = instances[0];
            var existingPath = existing.GetAttributeValue<string>("traversedpath") ?? string.Empty;
            var pathParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(existingPath))
            {
                foreach (var p in existingPath.Split(','))
                {
                    var trimmed = p.Trim();
                    if (!string.IsNullOrWhiteSpace(trimmed)) pathParts.Add(trimmed);
                }
            }

            var stageIdStr = targetStageId.Value.ToString();
            if (!pathParts.Exists(p => string.Equals(p, stageIdStr, StringComparison.OrdinalIgnoreCase)))
                pathParts.Add(stageIdStr);

            var updateInstance = new Entity(bpfEntityName, existing.Id)
            {
                ["activestageid"] = new EntityReference("processstage", targetStageId.Value),
                ["traversedpath"] = string.Join(",", pathParts)
            };
            effectiveWriter.Update(updateInstance);
            trace.Trace($"[BPF] Mirrored instance {existing.Id} in '{bpfEntityName}' -> '{stageName}'");
        }
    }
}
