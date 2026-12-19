namespace VNEXTInternshipCRM.Plugins.Constants
{
    public static class SC // StatusCodes
    {
        // ── statecode ────────────────────────────────────────────────
        public const int Active   = 0;
        public const int Inactive = 1;

        // ── Lead Defaults (BR01) ─────────────────────────────────────
        public const int LeadSource_Referral = 100000001;
        public const int LeadRating_Warm     = 100000001;

        // ── Lead statuscode ──────────────────────────────────────────
        public const int Lead_New          = 1;
        public const int Lead_Contacted    = 127440001;
        public const int Lead_Qualified    = 2;
        public const int Lead_Disqualified = 127440002;

        // ── Opportunity statuscode ───────────────────────────────────
        public const int Opp_Open = 1;
        public const int Opp_Won  = 100000001;
        public const int Opp_Lost = 100000002;

        // ── Opportunity Stage ────────────────────────────────────────
        public const int Stage_Qualify = 100000000;
        public const int Stage_Develop = 100000001;
        public const int Stage_Propose = 100000002;
        public const int Stage_Close   = 100000003;

        public static int ProbabilityFor(int stage)
        {
            switch (stage)
            {
                case Stage_Qualify: return 10;
                case Stage_Develop: return 30;
                case Stage_Propose: return 60;
                case Stage_Close:   return 90;
                default:            return 0;
            }
        }

        // ── Disqualification Reason ──────────────────────────────────
        public const int Disq_NoFit      = 100000000;
        public const int Disq_NoBudget   = 100000001;
        public const int Disq_NoResponse = 100000002;
        public const int Disq_Duplicate  = 100000003;

        // ── Loss Reason ──────────────────────────────────────────────
        public const int Loss_Price      = 100000000;
        public const int Loss_Timing     = 100000001;
        public const int Loss_Competitor = 100000002;
        public const int Loss_NoBudget   = 100000003;
        public const int Loss_NoDecision = 100000004;
        public const int Loss_Other      = 100000005;

        // ── Approval Result ──────────────────────────────────────────
        public const int AR_Pending    = 100000000;
        public const int AR_Approved   = 100000001;
        public const int AR_Rejected   = 100000002;
        public const int AR_Superseded = 100000003;
        public const int AR_Cancelled  = 100000005; // 100000004 unused

        // ── Account Type ─────────────────────────────────────────────
        public const int AccType_Prospect = 100000000;
        public const int AccType_Customer = 100000001;
        public const int AccType_Partner  = 100000002;

        // ── Contact Preferred Method ─────────────────────────────────
        public const int PrefMethod_Email = 100000000;
        public const int PrefMethod_Phone = 100000001;

        // ── Business Thresholds ──────────────────────────────────────
        public const decimal ApprovalAmount   = 50000m;
        public const decimal ApprovalDiscount = 10.00m; // strictly > 10 triggers
        public const decimal MaxDiscountPct   = 30.00m;
        public const decimal MaxUnitPrice     = 1000000m;
        public const decimal MaxTotal         = 1000000000m;
        public const decimal MaxQuantity      = 10000m;
    }
}
