namespace VNEXTInternshipCRM.Plugins.Constants
{
    public static class E // EntityNames — short alias for readability
    {
        // ── Custom Tables ──────────────────────────────────────────────
        public const string Lead            = "vn_lead";
        public const string Opportunity     = "vn_opportunity";
        public const string Product         = "vn_product";
        public const string OpportunityLine = "vn_line";
        public const string ApprovalRequest = "vn_approvalrequest";

        // ── Native Tables ──────────────────────────────────────────────
        public const string Account         = "account";
        public const string Contact         = "contact";
        public const string Task            = "task";
        public const string PhoneCall       = "phonecall";
        public const string SystemUser      = "systemuser";

        // ── Lead Fields ────────────────────────────────────────────────
        public const string Lead_Name             = "vn_name";
        public const string Lead_FirstName        = "vn_firstname";
        public const string Lead_LastName         = "vn_lastname";
        public const string Lead_CompanyName      = "vn_companyname";
        public const string Lead_Email            = "vn_email";
        public const string Lead_Phone            = "vn_phone";
        public const string Lead_Source           = "vn_source";
        public const string Lead_Rating           = "vn_rating";
        public const string Lead_Need             = "vn_need";
        public const string Lead_NextStep         = "vn_nextstep";
        public const string Lead_Budget           = "vn_budget";
        public const string Lead_BuyingTargetDate = "vn_buyingtargetdate";
        public const string Lead_NextFollowUpDate = "vn_nextfollowupdate";
        public const string Lead_DisqualReason    = "vn_disqualificationreason";
        public const string Lead_DisqualComments  = "vn_disqualificationcomments";
        public const string Lead_DuplicateOf      = "vn_duplicateof";
        public const string Lead_Account          = "vn_account";
        public const string Lead_Contact          = "vn_contact";
        public const string Lead_Opportunity      = "vn_opportunity";
        public const string Lead_QualifiedOn      = "vn_qualifiedon";
        public const string Lead_DisqualifiedOn   = "vn_disqualifiedon";

        // ── Opportunity Fields ─────────────────────────────────────────
        public const string Opp_Name             = "vn_name";
        public const string Opp_Account          = "vn_accountd";
        public const string Opp_PrimaryContact   = "vn_primarycontactd";
        public const string Opp_OriginatingLead  = "vn_originatinglead";
        public const string Opp_Stage            = "vn_stage";
        public const string Opp_Probability      = "vn_probability";
        public const string Opp_ExpectedClose    = "vn_expectedclosedate";
        public const string Opp_Need             = "vn_need";
        public const string Opp_ProposalSummary  = "vn_proposalsummary";
        public const string Opp_DecisionMaker    = "vn_decisionmaker";
        public const string Opp_Budget           = "vn_budget";
        public const string Opp_BuyingTarget     = "vn_buyingtargetdate";
        public const string Opp_NextStep         = "vn_nextstep";
        public const string Opp_NextFollowUp     = "vn_nextfollowupdate";
        public const string Opp_Total            = "vn_total";
        public const string Opp_MaxDiscount      = "vn_maxdiscount";
        public const string Opp_CurrentApproval  = "vn_currentapproval";
        public const string Opp_LastProgressOn   = "vn_lastprogresson";
        public const string Opp_StageEnteredOn   = "vn_stageenteredon";
        public const string Opp_ActualCloseDate  = "vn_actualclosedate";
        public const string Opp_ClosedAmount     = "vn_closedamount";
        public const string Opp_CloseComments    = "vn_closecomments";
        public const string Opp_LossReason       = "vn_lossreason";
        public const string Opp_CommandSequence  = "vn_commandsequence";

        // ── Product Fields ─────────────────────────────────────────────
        public const string Prod_Name        = "vn_name";
        public const string Prod_SKU         = "vn_sku";
        public const string Prod_Description = "vn_description";
        public const string Prod_UnitPrice   = "vn_unitprice";

        // ── Opportunity Line Fields ────────────────────────────────────
        public const string Line_Opportunity     = "vn_opportunity";
        public const string Line_Product         = "vn_product";
        public const string Line_SnapshotSKU     = "vn_snapshotsku";
        public const string Line_SnapshotName    = "vn_snapshotname";
        public const string Line_UnitPrice       = "vn_unitprice";
        public const string Line_Quantity        = "vn_quantity";
        public const string Line_DiscountPct     = "vn_discountpercen";
        public const string Line_GrossAmount     = "vn_grossamount";
        public const string Line_DiscountAmount  = "vn_discountamount";
        public const string Line_NetAmount       = "vn_netamount";

        // ── Approval Request Fields ────────────────────────────────────
        public const string AR_Name             = "vn_name";
        public const string AR_PrimaryName      = "vn_approvalrequestname";
        public const string AR_Opportunity      = "vn_opportunity";
        public const string AR_DealOwner        = "vn_dealowner";
        public const string AR_Approver         = "vn_approver";
        public const string AR_Total            = "vn_total";
        public const string AR_MaxDiscount      = "vn_maxdiscount";
        public const string AR_SubmittedOn      = "vn_submittedon";
        public const string AR_Result           = "vn_result";
        public const string AR_Responder        = "vn_responder";
        public const string AR_RespondedOn      = "vn_respondedon";
        public const string AR_ResponseComments = "vn_responsecomments";

        // ── Contact Fields ─────────────────────────────────────────────
        public const string Ct_LastName         = "lastname";
        public const string Ct_FirstName        = "firstname";
        public const string Ct_ParentCustomer   = "parentcustomerid";
        public const string Ct_Email            = "emailaddress1";
        public const string Ct_Phone            = "mobilephone";
        public const string Ct_JobTitle         = "jobtitle";
        public const string Ct_PreferredMethod  = "vn_preferredmethod";
        public const string Ct_DoNotContact     = "vn_donotcontact";

        // ── Account Fields ─────────────────────────────────────────────
        public const string Acc_Name            = "name";
        public const string Acc_Type            = "vn_vn_accounttype";
        public const string Acc_PrimaryContact  = "primarycontactid";

        // ── Activity Fields ────────────────────────────────────────────
        public const string Task_AutomationKey  = "vn_vn_automationkey";
        public const string Task_Regarding      = "regardingobjectid";
        public const string Act_ScheduledStart  = "scheduledstart";
        public const string Act_ScheduledEnd    = "scheduledend";
        public const string Phone_From          = "from";
        public const string Phone_To            = "to";

        // ── Common ─────────────────────────────────────────────────────
        public const string OwnerId               = "ownerid";
        public const string StateCode             = "statecode";
        public const string StatusCode            = "statuscode";
        public const string CreatedOn             = "createdon";
        public const string TransactionCurrencyId = "transactioncurrencyid";
        public const string OwningBusinessUnit    = "owningbusinessunit";
        public const string SysUser_Manager       = "parentsystemuserid";
        public const string SysUser_BusinessUnit  = "businessunitid";
        public const string SysUser_IsDisabled    = "isdisabled";
        public const string SysUser_EntraId       = "azureactivedirectoryobjectid";
        public const string SysUser_FullName      = "fullname";
        public const string Role_Name             = "name";

        // ── Custom API names ───────────────────────────────────────────
        public const string Api_QualifyLead           = "vn_QualifyLead";
        public const string Api_TransitionOpportunity = "vn_TransitionOpportunity";
        public const string Api_EditOpportunityLine   = "vn_EditOpportunityLine";
        public const string Api_ManageDealApproval    = "vn_ManageDealApproval";
    }
}
