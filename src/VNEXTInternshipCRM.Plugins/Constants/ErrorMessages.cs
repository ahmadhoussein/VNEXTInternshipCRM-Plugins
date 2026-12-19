namespace VNEXTInternshipCRM.Plugins.Constants
{
    public static class Err
    {
        public const string CRM001 = "CRM001: Invalid Lead state. The Lead must be Active/Contacted to qualify.";
        public const string CRM002 = "CRM002: Incomplete qualification. Required: company name, email or phone, business need, next step, follow-up date.";
        public const string CRM003 = "CRM003: Invalid customer selection. Select an existing active Account+Contact pair, or request new customer creation.";
        public const string CRM004 = "CRM004: The selected Contact does not belong to the selected Account.";
        public const string CRM005 = "CRM005: Lead is already closed or Opportunity direct creation is not permitted. Use Lead qualification (EXT10).";
        public const string CRM006 = "CRM006: This record or field is protected and cannot be modified.";
        public const string CRM007 = "CRM007: Stage readiness check failed. Required fields for this stage are missing or invalid.";
        public const string CRM008 = "CRM008: Invalid product, quantity, or discount. Quantity: 0–10000 (3 decimals). Discount: 0–30% (2 decimals).";
        public const string CRM009 = "CRM009: Pricing calculation error or overflow. Total cannot exceed 1,000,000,000.";
        public const string CRM010 = "CRM010: Opportunity Lines must be managed via EXT12 Add/Remove. Direct CRUD is not permitted.";
        public const string CRM012 = "CRM012: A current Approved request is required to close this Opportunity as Won.";
        public const string CRM013 = "CRM013: Unauthorized approval decision.";
        public const string CRM014 = "CRM014: Invalid closure. Check comments, actual close date (must be between creation date and today), and stage requirements.";
        public const string CRM015 = "CRM015: Completed or cancelled activity records cannot be modified or deleted.";
        public const string CRM016 = "CRM016: Invalid Regarding target or activity participants.";
        public const string CRM017 = "CRM017: Product SKU cannot be changed while it is referenced by existing Lines.";
        public const string CRM018 = "CRM018: Unauthorized owner change.";
        public const string CRM020 = "CRM020: Do Not Contact is set for this customer. Customer-addressed drafts are blocked.";
        public const string CRM021 = "CRM021: Stale record version. Refresh the record and retry.";
        public const string CRM022 = "CRM022: Approval is not required for this Opportunity (Total < 50,000 and no Line discount > 10%).";
    }
}
