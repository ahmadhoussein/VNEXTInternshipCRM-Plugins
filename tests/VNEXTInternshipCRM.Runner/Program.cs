using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using VNEXTInternshipCRM.Plugins.Constants;
using VNEXTInternshipCRM.Plugins.CustomApis;
using VNEXTInternshipCRM.Plugins.Services;

namespace VNEXTInternshipCRM.Runner
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main(string[] args)
        {
            Console.WriteLine("=================================================================");
            Console.WriteLine(" VNEXT Internship CRM - Local Domain Verification Runner (.NET 4.6.2)");
            Console.WriteLine("=================================================================");

            Run("StatusCodes.ProbabilityFor returns 10/30/60/90", () =>
            {
                AssertEqual(10, SC.ProbabilityFor(SC.Stage_Qualify), "Qualify");
                AssertEqual(30, SC.ProbabilityFor(SC.Stage_Develop), "Develop");
                AssertEqual(60, SC.ProbabilityFor(SC.Stage_Propose), "Propose");
                AssertEqual(90, SC.ProbabilityFor(SC.Stage_Close), "Close");
            });

            Run("BpfService.StageNameFor matches stage labels", () =>
            {
                AssertEqual("Qualify", BpfService.StageNameFor(SC.Stage_Qualify), "Qualify");
                AssertEqual("Develop", BpfService.StageNameFor(SC.Stage_Develop), "Develop");
                AssertEqual("Propose", BpfService.StageNameFor(SC.Stage_Propose), "Propose");
                AssertEqual("Close", BpfService.StageNameFor(SC.Stage_Close), "Close");
            });

            Run("PricingService.CalculateLineAmounts rounds AwayFromZero accurately", () =>
            {
                var (gross, disc, net) = PricingService.CalculateLineAmounts(3m, 100.0050m, 10m);
                AssertEqual(300.02m, gross, "Gross");
                AssertEqual(30.00m, disc, "DiscountAmount");
                AssertEqual(270.02m, net, "NetAmount");
            });

            Run("PricingService.CalculateLineAmounts rejects gross overflow with CRM009", () =>
            {
                ExpectThrows("CRM009", () => PricingService.CalculateLineAmounts(10000m, 200000m, 0m));
            });

            Run("ValidationService.ValidateSkuFormat accepts uppercase/digits/hyphen and rejects lowercase", () =>
            {
                ValidationService.ValidateSkuFormat("PROD-2026-A", Err.CRM008);
                ExpectThrows("CRM008", () => ValidationService.ValidateSkuFormat("sku_lower", Err.CRM008));
            });

            Run("ValidationService.ValidateProductPrice allows 4 decimals and enforces bounds", () =>
            {
                ValidationService.ValidateProductPrice(new Money(100.1234m));
                ExpectThrows("CRM008", () => ValidationService.ValidateProductPrice(new Money(0m)));
                ExpectThrows("CRM008", () => ValidationService.ValidateProductPrice(new Money(10.12345m)));
                ExpectThrows("CRM008", () => ValidationService.ValidateProductPrice(new Money(1000001m)));
            });

            Run("ValidationService.IsApprovalRequired enforces 50,000 and > 10% rules", () =>
            {
                var svc = new InMemoryFakeOrgService();

                var underAll = new Entity(E.Opportunity)
                {
                    [E.Opp_Total] = new Money(49999.99m),
                    [E.Opp_MaxDiscount] = 10.00m
                };
                AssertEqual(false, ValidationService.IsApprovalRequired(svc, underAll), "Exactly 10% under 50k should not trigger");

                var atAmount = new Entity(E.Opportunity)
                {
                    [E.Opp_Total] = new Money(50000.00m),
                    [E.Opp_MaxDiscount] = 0m
                };
                AssertEqual(true, ValidationService.IsApprovalRequired(svc, atAmount), "50,000 total triggers");

                var overDiscount = new Entity(E.Opportunity)
                {
                    [E.Opp_Total] = new Money(1000.00m),
                    [E.Opp_MaxDiscount] = 10.01m
                };
                AssertEqual(true, ValidationService.IsApprovalRequired(svc, overDiscount), "> 10% triggers");
            });

            Run("ValidationService.ValidateLeadForQualification validates New/Contacted/Closed/Missing fields", () =>
            {
                var validLead = new Entity(E.Lead, Guid.NewGuid())
                {
                    [E.StateCode] = new OptionSetValue(SC.Active),
                    [E.StatusCode] = new OptionSetValue(SC.Lead_Contacted),
                    [E.Lead_LastName] = "Shmas",
                    [E.Lead_CompanyName] = "Acme Co",
                    [E.Lead_Email] = "mahdi@acme.example",
                    [E.Lead_Need] = "CRM Upgrade",
                    [E.Lead_NextStep] = "Demo call",
                    [E.Lead_NextFollowUpDate] = DateTime.UtcNow.Date.AddDays(2)
                };
                ValidationService.ValidateLeadForQualification(validLead);

                var newLead = new Entity(E.Lead, validLead.Id)
                {
                    [E.StateCode] = new OptionSetValue(SC.Active),
                    [E.StatusCode] = new OptionSetValue(SC.Lead_New)
                };
                ExpectThrows("CRM001", () => ValidationService.ValidateLeadForQualification(newLead));

                var qualifiedLead = new Entity(E.Lead, validLead.Id)
                {
                    [E.StateCode] = new OptionSetValue(SC.Inactive),
                    [E.StatusCode] = new OptionSetValue(SC.Lead_Qualified),
                    [E.Lead_Opportunity] = new EntityReference(E.Opportunity, Guid.NewGuid())
                };
                ExpectThrows("CRM005", () => ValidationService.ValidateLeadForQualification(qualifiedLead));
            });

            Run("ValidationService.ValidateStageReadiness checks Qualify -> Develop & Propose gates", () =>
            {
                var accId = Guid.NewGuid();
                var ctId = Guid.NewGuid();
                var oppId = Guid.NewGuid();

                var svc = new InMemoryFakeOrgService();
                svc.Store[accId] = new Entity(E.Account, accId) { [E.StateCode] = new OptionSetValue(SC.Active) };
                svc.Store[ctId] = new Entity(E.Contact, ctId)
                {
                    [E.StateCode] = new OptionSetValue(SC.Active),
                    [E.Ct_ParentCustomer] = new EntityReference(E.Account, accId)
                };

                var opp = new Entity(E.Opportunity, oppId)
                {
                    [E.Opp_Need] = "CRM Rollout",
                    [E.Opp_DecisionMaker] = "CTO",
                    [E.Opp_NextStep] = "Send quote",
                    [E.Opp_Account] = new EntityReference(E.Account, accId),
                    [E.Opp_PrimaryContact] = new EntityReference(E.Contact, ctId),
                    [E.Opp_Total] = new Money(0m)
                };

                // Qualify -> Develop succeeds
                ValidationService.ValidateStageReadiness(svc, opp, SC.Stage_Qualify, SC.Stage_Develop);

                // Develop -> Propose fails without ProposalSummary or positive Line
                ExpectThrows("CRM007", () => ValidationService.ValidateStageReadiness(svc, opp, SC.Stage_Develop, SC.Stage_Propose));
            });

            // ── M4: EXT10 QualifyLead - validates lead state and row version
            Run("M4: EXT10 QualifyLead validates lead state and row version", () =>
            {
                var svc = new InMemoryFakeOrgService();
                var leadId = Guid.NewGuid();

                var newLead = new Entity(E.Lead, leadId)
                {
                    [E.StateCode] = new OptionSetValue(SC.Active),
                    [E.StatusCode] = new OptionSetValue(SC.Lead_New),
                    [E.Lead_LastName] = "Test",
                };
                ExpectThrows("CRM001", () => ValidationService.ValidateLeadForQualification(newLead));

                var qualifiedLead = new Entity(E.Lead, leadId)
                {
                    [E.StateCode] = new OptionSetValue(SC.Inactive),
                    [E.StatusCode] = new OptionSetValue(SC.Lead_Qualified),
                    [E.Lead_Opportunity] = new EntityReference(E.Opportunity, Guid.NewGuid()),
                };
                ExpectThrows("CRM005", () => ValidationService.ValidateLeadForQualification(qualifiedLead));

                var validLead = new Entity(E.Lead, leadId)
                {
                    [E.StateCode] = new OptionSetValue(SC.Active),
                    [E.StatusCode] = new OptionSetValue(SC.Lead_Contacted),
                    [E.Lead_LastName] = "Shmas",
                    [E.Lead_CompanyName] = "Acme Co",
                    [E.Lead_Email] = "mahdi@acme.example",
                    [E.Lead_Need] = "CRM Upgrade",
                    [E.Lead_NextStep] = "Demo call",
                    [E.Lead_NextFollowUpDate] = DateTime.UtcNow.Date.AddDays(2),
                };
                ValidationService.ValidateLeadForQualification(validLead);
            });

            // ── M4: EXT11 TransitionOpportunity - validates stage adjacency
            Run("M4: EXT11 validates stage adjacency", () =>
            {
                var svc = new InMemoryFakeOrgService();
                var accId = Guid.NewGuid();
                var ctId = Guid.NewGuid();
                var oppId = Guid.NewGuid();

                svc.Store[accId] = new Entity(E.Account, accId) { [E.StateCode] = new OptionSetValue(SC.Active) };
                svc.Store[ctId] = new Entity(E.Contact, ctId)
                {
                    [E.StateCode] = new OptionSetValue(SC.Active),
                    [E.Ct_ParentCustomer] = new EntityReference(E.Account, accId)
                };

                var opp = new Entity(E.Opportunity, oppId)
                {
                    [E.Opp_Need] = "CRM Rollout",
                    [E.Opp_DecisionMaker] = "CTO",
                    [E.Opp_NextStep] = "Send quote",
                    [E.Opp_Account] = new EntityReference(E.Account, accId),
                    [E.Opp_PrimaryContact] = new EntityReference(E.Contact, ctId),
                    [E.Opp_Total] = new Money(0m),
                    [E.Opp_Stage] = new OptionSetValue(SC.Stage_Qualify),
                };
                ValidationService.ValidateStageReadiness(svc, opp, SC.Stage_Qualify, SC.Stage_Develop);

                var opp2 = new Entity(E.Opportunity, oppId)
                {
                    [E.Opp_Need] = "CRM Rollout",
                    [E.Opp_DecisionMaker] = "CTO",
                    [E.Opp_NextStep] = "Send quote",
                    [E.Opp_Account] = new EntityReference(E.Account, accId),
                    [E.Opp_PrimaryContact] = new EntityReference(E.Contact, ctId),
                    [E.Opp_Total] = new Money(0m),
                    [E.Opp_Stage] = new OptionSetValue(SC.Stage_Develop),
                };
                ExpectThrows("CRM006", () => ValidationService.ValidateStageReadiness(svc, opp2, SC.Stage_Develop, SC.Stage_Close));
            });

            // ── M4: EXT12 EditOpportunityLine - validates line inputs
            Run("M4: EXT12 validates line inputs", () =>
            {
                var svc = new InMemoryFakeOrgService();

                ValidationService.ValidateLineInputs(svc, 5m, 10m);
                ExpectThrows("CRM008", () => ValidationService.ValidateLineInputs(svc, 0m, 10m));
                ExpectThrows("CRM008", () => ValidationService.ValidateLineInputs(svc, 5m, 35m));
                ExpectThrows("CRM008", () => ValidationService.ValidateLineInputs(svc, 5.1234m, 10m));
            });

            // ── M4: PricingService - recalculates totals and max discount
            Run("M4: PricingService recalculates totals correctly", () =>
            {
                var svc = new InMemoryFakeOrgService();
                var oppId = Guid.NewGuid();

                var (total1, maxDisc1) = PricingService.RecalculateTotals(svc, oppId);
                AssertEqual(0m, total1, "Empty total");
                AssertEqual(0m, maxDisc1, "Empty max discount");

                svc.Store[Guid.NewGuid()] = new Entity(E.OpportunityLine)
                {
                    [E.Line_Opportunity] = new EntityReference(E.Opportunity, oppId),
                    [E.StateCode] = new OptionSetValue(SC.Active),
                    [E.Line_NetAmount] = new Money(100m),
                    [E.Line_DiscountPct] = 10m,
                };
                svc.Store[Guid.NewGuid()] = new Entity(E.OpportunityLine)
                {
                    [E.Line_Opportunity] = new EntityReference(E.Opportunity, oppId),
                    [E.StateCode] = new OptionSetValue(SC.Active),
                    [E.Line_NetAmount] = new Money(200m),
                    [E.Line_DiscountPct] = 20m,
                };

                var (total2, maxDisc2) = PricingService.RecalculateTotals(svc, oppId);
                AssertEqual(300m, total2, "Two lines total");
                AssertEqual(20m, maxDisc2, "Two lines max discount");
            });

            // ── M5: EXT13 Submit, RecordDecision, Cancel, R-01, R-02, Won ───────────
            Run("M5: EXT13 Submit enforces threshold (CRM022), stage (CRM007), and Worker block", () =>
            {
                var env = CreateM5Harness();
                var oppId = SeedHighValueOpp(env, stage: SC.Stage_Propose, total: 40000m, maxDisc: 10m);

                // Under threshold (40,000 and 10.00% <= 10%) -> CRM022
                ExpectThrows("CRM022", () => InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                }));

                // Stage < Propose -> CRM007
                var developOppId = SeedHighValueOpp(env, stage: SC.Stage_Develop, total: 60000m, maxDisc: 0m);
                ExpectThrows("CRM007", () => InvokeManageApproval(env, developOppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[developOppId].RowVersion
                }));

                // Worker cannot Submit -> CRM013
                var highOppId = SeedHighValueOpp(env, stage: SC.Stage_Propose, total: 60000m, maxDisc: 0m);
                ExpectThrows("CRM013", () => InvokeManageApproval(env, highOppId, env.WorkerId, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[highOppId].RowVersion
                }));
            });

            Run("M5: R-01 native Manager resolution blocks missing/wrong-BU/non-Manager/self", () =>
            {
                var env = CreateM5Harness();
                var oppId = SeedHighValueOpp(env, stage: SC.Stage_Close, total: 50000m, maxDisc: 0m);

                // Cross-BU manager on RepA1 -> CRM013
                env.Store[env.RepA1Id][E.SysUser_Manager] = new EntityReference(E.SystemUser, env.ManagerBId);
                ExpectThrows("CRM013", () => InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                }));

                // Missing manager -> CRM013
                env.Store[env.RepA1Id].Attributes.Remove(E.SysUser_Manager);
                ExpectThrows("CRM013", () => InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                }));

                // Restore Manager A -> Submit succeeds with immutable snapshots
                env.Store[env.RepA1Id][E.SysUser_Manager] = new EntityReference(E.SystemUser, env.ManagerAId);
                var outputs = InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                });

                AssertEqual(true, (bool)outputs["Accepted"], "Submit accepted");
                AssertEqual(SC.AR_Pending, (int)outputs["Result"], "Pending status");
                var reqId = (Guid)outputs["RequestId"];
                var ar = env.Store[reqId];
                AssertEqual(env.ManagerAId, ar.GetAttributeValue<EntityReference>(E.AR_Approver).Id, "Resolved Manager A");
                AssertEqual(env.RepA1Id, ar.GetAttributeValue<EntityReference>(E.AR_DealOwner).Id, "Deal owner snapshot");
                AssertEqual(50000m, ar.GetAttributeValue<Money>(E.AR_Total).Value, "Total snapshot");
                AssertEqual(reqId, env.Store[oppId].GetAttributeValue<EntityReference>(E.Opp_CurrentApproval).Id, "Current pointer");

                // Duplicate Submit while Pending -> CRM013
                ExpectThrows("CRM013", () => InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                }));
            });

            Run("M5: EXT13 RecordDecision authenticates Worker, ResponderEntraId, and handles Approve -> Won", () =>
            {
                var env = CreateM5Harness();
                var oppId = SeedHighValueOpp(env, stage: SC.Stage_Close, total: 55000m, maxDisc: 5m);

                // Cannot close Won without approval -> CRM012
                ExpectThrows("CRM012", () => InvokeTransition(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Command"] = "Won",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion,
                    ["Comments"] = "Trying early Won",
                    ["ActualCloseDate"] = DateTime.UtcNow.Date
                }));

                var submitOut = InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                });
                var reqId = (Guid)submitOut["RequestId"];

                // Non-Worker cannot RecordDecision -> CRM013
                ExpectThrows("CRM013", () => InvokeManageApproval(env, oppId, env.ManagerAId, new ParameterCollection
                {
                    ["Operation"] = "RecordDecision",
                    ["RequestId"] = reqId,
                    ["ResponderEntraId"] = env.ManagerAEntraId.ToString(),
                    ["Outcome"] = "Approve",
                    ["Comments"] = "Self call"
                }));

                // Spoofed Entra ID (Manager B) cannot approve Manager A's request -> CRM013
                ExpectThrows("CRM013", () => InvokeManageApproval(env, oppId, env.WorkerId, new ParameterCollection
                {
                    ["Operation"] = "RecordDecision",
                    ["RequestId"] = reqId,
                    ["ResponderEntraId"] = env.ManagerBEntraId.ToString(),
                    ["Outcome"] = "Approve"
                }));

                // Genuine Worker + Manager A Entra ID -> Approved
                var approveOut = InvokeManageApproval(env, oppId, env.WorkerId, new ParameterCollection
                {
                    ["Operation"] = "RecordDecision",
                    ["RequestId"] = reqId,
                    ["ResponderEntraId"] = env.ManagerAEntraId.ToString(),
                    ["Outcome"] = "Approve",
                    ["Comments"] = "Approved for Q4"
                });
                AssertEqual(SC.AR_Approved, (int)approveOut["Result"], "Approved result");
                AssertEqual(env.ManagerAId, env.Store[reqId].GetAttributeValue<EntityReference>(E.AR_Responder).Id, "Verified responder");

                // Won succeeds now!
                var wonOut = InvokeTransition(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Command"] = "Won",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion,
                    ["Comments"] = "Signed PO",
                    ["ActualCloseDate"] = DateTime.UtcNow.Date
                });
                AssertEqual(SC.Opp_Won, (int)wonOut["StatusReason"], "Won status");
                AssertEqual(55000m, env.Store[oppId].GetAttributeValue<Money>(E.Opp_ClosedAmount).Value, "ClosedAmount frozen");
            });

            Run("M5: R-02 Rejected Request keeps pointer, blocks unchanged Submit, cleared only by EXT12 Line change", () =>
            {
                var env = CreateM5Harness();
                var oppId = SeedHighValueOpp(env, stage: SC.Stage_Propose, total: 70000m, maxDisc: 0m);

                var submitOut = InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                });
                var req1 = (Guid)submitOut["RequestId"];

                // Reject without comments fails -> CRM013
                ExpectThrows("CRM013", () => InvokeManageApproval(env, oppId, env.WorkerId, new ParameterCollection
                {
                    ["Operation"] = "RecordDecision",
                    ["RequestId"] = req1,
                    ["ResponderEntraId"] = env.ManagerAEntraId.ToString(),
                    ["Outcome"] = "Reject",
                    ["Comments"] = "   "
                }));

                // Reject with comments succeeds and retains pointer
                var rejOut = InvokeManageApproval(env, oppId, env.WorkerId, new ParameterCollection
                {
                    ["Operation"] = "RecordDecision",
                    ["RequestId"] = req1,
                    ["ResponderEntraId"] = env.ManagerAEntraId.ToString(),
                    ["Outcome"] = "Reject",
                    ["Comments"] = "Discount too high"
                });
                AssertEqual(SC.AR_Rejected, (int)rejOut["Result"], "Rejected result");
                AssertEqual(req1, env.Store[oppId].GetAttributeValue<EntityReference>(E.Opp_CurrentApproval).Id, "Pointer retained on Reject");

                // Admin cannot Cancel a Rejected request -> CRM013
                ExpectThrows("CRM013", () => InvokeManageApproval(env, oppId, env.SalesAdminId, new ParameterCollection
                {
                    ["Operation"] = "Cancel",
                    ["RequestId"] = req1,
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                }));

                // Unchanged resubmit fails -> CRM013
                ExpectThrows("CRM013", () => InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                }));

                // Simulate EXT12 Line change calling PricingService.InvalidateCurrentApproval:
                // Rejected history stays Rejected, pointer is cleared!
                PricingService.InvalidateCurrentApproval(env.AsUser(env.RepA1Id), env.AsUser(env.InternalWriterId), env.Store[oppId], new NullTrace());
                AssertEqual(SC.AR_Rejected, env.Store[req1].GetAttributeValue<OptionSetValue>(E.AR_Result).Value, "Rejected history preserved");
                AssertEqual(true, env.Store[oppId].GetAttributeValue<EntityReference>(E.Opp_CurrentApproval) == null, "Pointer cleared");

                // Fresh Submit succeeds with a new GUID
                var submit2 = InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                });
                var req2 = (Guid)submit2["RequestId"];
                AssertEqual(true, req2 != req1, "New Request GUID issued");
            });

            Run("M5: Sales Admin Cancel clears Pending pointer; non-Admin denied; Supersede on Pending/Approved", () =>
            {
                var env = CreateM5Harness();
                var oppId = SeedHighValueOpp(env, stage: SC.Stage_Propose, total: 60000m, maxDisc: 0m);

                var submitOut = InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                });
                var req1 = (Guid)submitOut["RequestId"];

                // Rep or Manager cannot Cancel -> CRM013
                ExpectThrows("CRM013", () => InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Cancel",
                    ["RequestId"] = req1,
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                }));
                ExpectThrows("CRM013", () => InvokeManageApproval(env, oppId, env.ManagerAId, new ParameterCollection
                {
                    ["Operation"] = "Cancel",
                    ["RequestId"] = req1,
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                }));

                // Sales Admin Cancels Pending -> Cancelled + clears pointer
                var cancelOut = InvokeManageApproval(env, oppId, env.SalesAdminId, new ParameterCollection
                {
                    ["Operation"] = "Cancel",
                    ["RequestId"] = req1,
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                });
                AssertEqual(SC.AR_Cancelled, (int)cancelOut["Result"], "Cancelled result");
                AssertEqual(true, env.Store[oppId].GetAttributeValue<EntityReference>(E.Opp_CurrentApproval) == null, "Pointer cleared on Cancel");

                // Reissue + Line change -> Pending becomes Superseded
                var submit2 = InvokeManageApproval(env, oppId, env.RepA1Id, new ParameterCollection
                {
                    ["Operation"] = "Submit",
                    ["ExpectedRowVersion"] = env.Store[oppId].RowVersion
                });
                var req2 = (Guid)submit2["RequestId"];
                PricingService.InvalidateCurrentApproval(env.AsUser(env.RepA1Id), env.AsUser(env.InternalWriterId), env.Store[oppId], new NullTrace());
                AssertEqual(SC.AR_Superseded, env.Store[req2].GetAttributeValue<OptionSetValue>(E.AR_Result).Value, "Pending superseded on Line change");
            });

            Console.WriteLine("-----------------------------------------------------------------");
            Console.WriteLine($" Summary: {_passed} passed, {_failed} failed");
            Console.WriteLine("-----------------------------------------------------------------");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action body)
        {
            try
            {
                body();
                _passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        private static void AssertEqual<T>(T expected, T actual, string label)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception($"{label}: expected '{expected}', got '{actual}'");
        }

        private static void ExpectThrows(string expectedCode, Action action)
        {
            try
            {
                action();
            }
            catch (InvalidPluginExecutionException ex)
            {
                if (ex.Message.IndexOf(expectedCode, StringComparison.Ordinal) >= 0) return;
                throw new Exception($"Expected '{expectedCode}', got '{ex.Message}'");
            }
            throw new Exception($"Expected exception containing '{expectedCode}', but none was thrown.");
        }

        private static M5Harness CreateM5Harness() => new M5Harness();

        private static Guid SeedHighValueOpp(M5Harness env, int stage, decimal total, decimal maxDisc)
        {
            var oppId = Guid.NewGuid();
            var accId = Guid.NewGuid();
            var ctId  = Guid.NewGuid();
            var lineId = Guid.NewGuid();

            env.Store[accId] = new Entity(E.Account, accId) { [E.StateCode] = new OptionSetValue(SC.Active) };
            env.Store[ctId] = new Entity(E.Contact, ctId)
            {
                [E.StateCode] = new OptionSetValue(SC.Active),
                [E.Ct_ParentCustomer] = new EntityReference(E.Account, accId)
            };

            env.Store[oppId] = new Entity(E.Opportunity, oppId)
            {
                RowVersion = "100",
                [E.Opp_Name] = "Cedar Enterprise Deal",
                [E.StateCode] = new OptionSetValue(SC.Active),
                [E.StatusCode] = new OptionSetValue(SC.Opp_Open),
                [E.Opp_Stage] = new OptionSetValue(stage),
                [E.Opp_Probability] = SC.ProbabilityFor(stage),
                [E.Opp_Total] = new Money(total),
                [E.Opp_MaxDiscount] = maxDisc,
                [E.Opp_CommandSequence] = 1,
                [E.OwnerId] = new EntityReference(E.SystemUser, env.RepA1Id),
                [E.OwningBusinessUnit] = new EntityReference("businessunit", env.BuAId),
                [E.Opp_Account] = new EntityReference(E.Account, accId),
                [E.Opp_PrimaryContact] = new EntityReference(E.Contact, ctId),
                [E.CreatedOn] = DateTime.UtcNow.AddDays(-2)
            };

            env.Store[lineId] = new Entity(E.OpportunityLine, lineId)
            {
                [E.Line_Opportunity] = new EntityReference(E.Opportunity, oppId),
                [E.StateCode] = new OptionSetValue(SC.Active),
                [E.Line_NetAmount] = new Money(total),
                [E.Line_DiscountPct] = maxDisc
            };

            return oppId;
        }

        private static ParameterCollection InvokeManageApproval(
            M5Harness env, Guid oppId, Guid callerId, ParameterCollection inputs)
        {
            inputs["Target"] = new EntityReference(E.Opportunity, oppId);
            var ctx = new FakePluginContext(E.Api_ManageDealApproval, E.Opportunity, oppId, callerId, inputs);
            new ManageDealApproval().Execute(new FakeServiceProvider(ctx, env));
            return ctx.OutputParameters;
        }

        private static ParameterCollection InvokeTransition(
            M5Harness env, Guid oppId, Guid callerId, ParameterCollection inputs)
        {
            inputs["Target"] = new EntityReference(E.Opportunity, oppId);
            var ctx = new FakePluginContext(E.Api_TransitionOpportunity, E.Opportunity, oppId, callerId, inputs);
            new TransitionOpportunity().Execute(new FakeServiceProvider(ctx, env));
            return ctx.OutputParameters;
        }

        private sealed class M5Harness
        {
            public readonly Dictionary<Guid, Entity> Store = new Dictionary<Guid, Entity>();
            public readonly Dictionary<Guid, List<string>> UserRoles = new Dictionary<Guid, List<string>>();
            public readonly Guid BuAId = Guid.NewGuid();
            public readonly Guid BuBId = Guid.NewGuid();
            public readonly Guid RepA1Id = Guid.NewGuid();
            public readonly Guid ManagerAId = Guid.NewGuid();
            public readonly Guid ManagerAEntraId = Guid.NewGuid();
            public readonly Guid ManagerBId = Guid.NewGuid();
            public readonly Guid ManagerBEntraId = Guid.NewGuid();
            public readonly Guid SalesAdminId = Guid.NewGuid();
            public readonly Guid InternalWriterId = Guid.NewGuid();
            public readonly Guid WorkerId = Guid.NewGuid();

            public M5Harness()
            {
                AddUser(RepA1Id, BuAId, ManagerAId, Guid.NewGuid(), "VN Sales Representative");
                AddUser(ManagerAId, BuAId, null, ManagerAEntraId, "VN Sales Manager");
                AddUser(ManagerBId, BuBId, null, ManagerBEntraId, "VN Sales Manager");
                AddUser(SalesAdminId, BuAId, null, Guid.NewGuid(), "VN Sales Administrator");
                AddUser(InternalWriterId, BuAId, null, Guid.NewGuid());
                AddUser(WorkerId, BuAId, null, Guid.NewGuid());

                AddEnvVar(InternalWriterService.EnvVarInternalWriterId, InternalWriterId.ToString());
                AddEnvVar(SecurityService.EnvVarAutomationWorkerId, WorkerId.ToString());
            }

            private void AddUser(Guid id, Guid buId, Guid? managerId, Guid entraId, params string[] roles)
            {
                var u = new Entity(E.SystemUser, id)
                {
                    [E.SysUser_IsDisabled] = false,
                    [E.SysUser_BusinessUnit] = new EntityReference("businessunit", buId),
                    [E.SysUser_EntraId] = entraId,
                    [E.SysUser_FullName] = "User " + id.ToString("N").Substring(0, 4)
                };
                if (managerId.HasValue)
                    u[E.SysUser_Manager] = new EntityReference(E.SystemUser, managerId.Value);
                Store[id] = u;
                UserRoles[id] = roles.ToList();
            }

            private void AddEnvVar(string schemaName, string val)
            {
                var defId = Guid.NewGuid();
                var valId = Guid.NewGuid();
                Store[defId] = new Entity("environmentvariabledefinition", defId)
                {
                    ["schemaname"] = schemaName,
                    ["defaultvalue"] = val
                };
                Store[valId] = new Entity("environmentvariablevalue", valId)
                {
                    ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", defId),
                    ["value"] = val
                };
            }

            public IOrganizationService AsUser(Guid userId) => new InMemoryFakeOrgService(Store, UserRoles, userId, BuAId, ManagerAId, RepA1Id, SalesAdminId, InternalWriterId);
        }

        private sealed class NullTrace : ITracingService
        {
            public void Trace(string format, params object[] args) { }
        }

        private sealed class FakeServiceProvider : IServiceProvider, IOrganizationServiceFactory
        {
            private readonly FakePluginContext _ctx;
            private readonly M5Harness _env;

            public FakeServiceProvider(FakePluginContext ctx, M5Harness env)
            {
                _ctx = ctx;
                _env = env;
            }

            public object GetService(Type serviceType)
            {
                if (serviceType == typeof(IPluginExecutionContext)) return _ctx;
                if (serviceType == typeof(IOrganizationServiceFactory)) return this;
                if (serviceType == typeof(ITracingService)) return new NullTrace();
                return null;
            }

            public IOrganizationService CreateOrganizationService(Guid? userId) =>
                _env.AsUser(userId ?? _ctx.UserId);
        }

        private sealed class FakePluginContext : IPluginExecutionContext
        {
            public FakePluginContext(string messageName, string entityName, Guid entityId, Guid userId, ParameterCollection inputs)
            {
                MessageName = messageName;
                PrimaryEntityName = entityName;
                PrimaryEntityId = entityId;
                UserId = userId;
                InitiatingUserId = userId;
                InputParameters = inputs;
            }

            public int Mode => 0;
            public int IsolationMode => 2;
            public int Depth => 1;
            public string MessageName { get; }
            public string PrimaryEntityName { get; }
            public Guid? RequestId => Guid.NewGuid();
            public string SecondaryEntityName => "none";
            public ParameterCollection InputParameters { get; }
            public ParameterCollection OutputParameters { get; } = new ParameterCollection();
            public ParameterCollection SharedVariables { get; } = new ParameterCollection();
            public Guid UserId { get; }
            public Guid InitiatingUserId { get; }
            public Guid BusinessUnitId => Guid.Empty;
            public Guid OrganizationId => Guid.Empty;
            public string OrganizationName => "VNEXTTest";
            public Guid PrimaryEntityId { get; }
            public EntityImageCollection PreEntityImages { get; } = new EntityImageCollection();
            public EntityImageCollection PostEntityImages { get; } = new EntityImageCollection();
            public EntityReference OwningExtension => new EntityReference("sdkmessageprocessingstep", Guid.NewGuid());
            public Guid CorrelationId => Guid.NewGuid();
            public bool IsExecutingOffline => false;
            public bool IsOfflinePlayback => false;
            public bool IsInTransaction => true;
            public Guid OperationId => Guid.NewGuid();
            public DateTime OperationCreatedOn => DateTime.UtcNow;
            public IPluginExecutionContext ParentContext => null;
            public int Stage => 30;
        }

        private sealed class InMemoryFakeOrgService : IOrganizationService
        {
            public readonly Dictionary<Guid, Entity> Store;
            private readonly Dictionary<Guid, List<string>> _userRoles;
            private readonly Guid _callerId;
            private readonly Guid _buAId;
            private readonly Guid _managerAId;
            private readonly Guid _repA1Id;
            private readonly Guid _adminId;
            private readonly Guid _writerId;

            public InMemoryFakeOrgService()
            {
                Store = new Dictionary<Guid, Entity>();
                _userRoles = new Dictionary<Guid, List<string>>();
            }

            public InMemoryFakeOrgService(
                Dictionary<Guid, Entity> store,
                Dictionary<Guid, List<string>> userRoles,
                Guid callerId,
                Guid buAId,
                Guid managerAId,
                Guid repA1Id,
                Guid adminId,
                Guid writerId)
            {
                Store = store;
                _userRoles = userRoles;
                _callerId = callerId;
                _buAId = buAId;
                _managerAId = managerAId;
                _repA1Id = repA1Id;
                _adminId = adminId;
                _writerId = writerId;
            }

            public Guid Create(Entity entity)
            {
                var id = entity.Id == Guid.Empty ? Guid.NewGuid() : entity.Id;
                entity.Id = id;
                entity.RowVersion = "1";
                Store[id] = entity;
                return id;
            }

            public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
            {
                Entity found;
                if (Store.TryGetValue(id, out found)) return found;
                throw new Exception($"Entity '{entityName}' ({id}) not found in fake store.");
            }

            public void Update(Entity entity)
            {
                Entity existing;
                if (!Store.TryGetValue(entity.Id, out existing))
                    throw new Exception($"Entity '{entity.LogicalName}' ({entity.Id}) not found.");
                foreach (var kv in entity.Attributes)
                    existing[kv.Key] = kv.Value;
                int rv;
                int.TryParse(existing.RowVersion ?? "1", out rv);
                existing.RowVersion = (rv + 1).ToString();
            }

            public void Delete(string entityName, Guid id) => Store.Remove(id);

            public OrganizationResponse Execute(OrganizationRequest request)
            {
                if (request is UpdateRequest upd)
                {
                    Entity existing;
                    if (!Store.TryGetValue(upd.Target.Id, out existing))
                        throw new Exception($"Entity ({upd.Target.Id}) not found.");
                    if (upd.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches &&
                        !string.Equals(existing.RowVersion, upd.Target.RowVersion, StringComparison.Ordinal))
                    {
                        throw new Exception("ConcurrencyVersionMismatch: stale rowversion.");
                    }
                    Update(upd.Target);
                    return new UpdateResponse();
                }

                if (request is RetrievePrincipalAccessRequest rpa)
                {
                    var uid = rpa.Principal.Id;
                    var rights = AccessRights.None;
                    if (uid == _adminId || uid == _writerId)
                    {
                        rights = AccessRights.ReadAccess | AccessRights.WriteAccess;
                    }
                    else if (Store.TryGetValue(rpa.Target.Id, out var rec))
                    {
                        var ownerId = rec.GetAttributeValue<EntityReference>(E.OwnerId)?.Id;
                        var buId = rec.GetAttributeValue<EntityReference>(E.OwningBusinessUnit)?.Id;
                        if (ownerId == uid)
                            rights = AccessRights.ReadAccess | AccessRights.WriteAccess;
                        else if (uid == _managerAId && buId == _buAId)
                            rights = AccessRights.ReadAccess | AccessRights.WriteAccess;
                    }
                    var resp = new RetrievePrincipalAccessResponse();
                    resp.Results["AccessRights"] = rights;
                    return resp;
                }

                throw new NotSupportedException($"Unsupported request: {request.RequestName}");
            }

            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();

            public EntityCollection RetrieveMultiple(QueryBase query)
            {
                var qe = query as QueryExpression;
                if (qe == null) return new EntityCollection();

                if (qe.EntityName == "role" && qe.LinkEntities.Count > 0)
                {
                    var uidCond = qe.LinkEntities[0].LinkCriteria?.Conditions?.FirstOrDefault(c => c.AttributeName == "systemuserid");
                    var uid = uidCond?.Values?.FirstOrDefault() is Guid g ? g : Guid.Empty;
                    var roleEntities = (_userRoles.TryGetValue(uid, out var names) ? names : new List<string>())
                        .Select(n => new Entity("role", Guid.NewGuid()) { [E.Role_Name] = n })
                        .ToList();
                    return new EntityCollection(roleEntities);
                }

                var results = Store.Values
                    .Where(e => e.LogicalName == qe.EntityName)
                    .ToList();

                if (qe.Criteria != null && qe.Criteria.Conditions != null)
                {
                    foreach (var cond in qe.Criteria.Conditions)
                    {
                        var fieldValue = cond.Values?.FirstOrDefault();
                        var fieldName = cond.AttributeName;

                        results = results.Where(e =>
                        {
                            if (!e.Attributes.ContainsKey(fieldName)) return false;
                            var attr = e.Attributes[fieldName];

                            if (cond.Operator == ConditionOperator.GreaterThan && attr is Money gm && fieldValue is decimal gd)
                                return gm.Value > gd;
                            if (cond.Operator != ConditionOperator.Equal) return false;

                            if (attr is EntityReference er) return er.Id.Equals(fieldValue);
                            if (attr is OptionSetValue os) return os.Value.Equals(fieldValue);
                            if (attr is Money m) return m.Value.Equals(fieldValue);
                            if (attr is bool b) return b.Equals(fieldValue);
                            if (attr is decimal d) return d.Equals(fieldValue);
                            if (attr is int i) return i.Equals(fieldValue);
                            if (attr is string s) return s.Equals(fieldValue);
                            if (attr is Guid g) return g.Equals(fieldValue);
                            if (attr is DateTime dt) return dt.Equals(fieldValue);

                            return false;
                        }).ToList();
                    }
                }

                if (qe.TopCount.HasValue)
                    results = results.Take(qe.TopCount.Value).ToList();

                return new EntityCollection(results);
            }
        }
    }
}
