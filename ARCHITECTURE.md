# VNEXT Internship 2026 CRM — Solution Architecture (M0–M5)

## 1. High-Level System Architecture

```mermaid
flowchart LR
    UI["Model-Driven App (crm vn)<br/>Command Bar JS: vn_vn_lead_commands / vn_vn_opportunity_commands"] -->|Invoke Custom APIs| APIs["Dataverse Custom APIs (Stage 30)<br/>vn_QualifyLead (EXT10)<br/>vn_TransitionOpportunity (EXT11)<br/>vn_EditOpportunityLine (EXT12)<br/>vn_ManageDealApproval (EXT13)"]
    Flows["M5 Power Automate Flows<br/>WF00-Notify / WF01 / WF02 / WF04"] -->|Worker RecordDecision| APIs
    UI -->|Direct UI CRUD on Editable Fields| Guards["Synchronous Plugins (Pre-Validation / Pre-Op)<br/>MasterDataValidation (PL01)<br/>SalesGuard (PL02)<br/>ActivityHistoryGuard (PL03)"]
    APIs -->|Coordinated Writes & RowVersion Checks| DB[("Dataverse Tables<br/>vn_lead, account, contact,<br/>vn_opportunity, vn_product,<br/>vn_line, vn_approvalrequest,<br/>task, phonecall")]
    APIs -.->|Mirror Stage| BPF["Opportunity Sales Process<br/>vn_opportunitysalesprocess"]
    Guards -->|Validate & Enforce Immutability| DB
    APIs -->|Scoped Elevation| Writer["InternalWriterService<br/>(vn_InternalWriterId)"]
```

## 2. Core Data Model & Alternate Keys

```mermaid
erDiagram
    vn_lead ||--o| vn_opportunity : "vn_originatinglead (Key: vn_originatingleadkey)"
    vn_lead }o--|| account : "vn_account"
    vn_lead }o--|| contact : "vn_contact"
    account ||--o{ contact : "parentcustomerid"
    account ||--o{ vn_opportunity : "vn_accountd"
    contact ||--o{ vn_opportunity : "vn_primarycontactd"
    vn_opportunity ||--o{ vn_line : "vn_line_opportunity_vn_opportunity"
    vn_product ||--o{ vn_line : "vn_product (Key: vn_sku)"
    vn_opportunity ||--o{ vn_approvalrequest : "vn_approvalrequest_opportunity_vn_opportunity"
    vn_opportunity ||--o{ task : "regardingobjectid (Key: vn_automationkey)"
    vn_lead ||--o{ task : "regardingobjectid"
```

## 3. Transaction Sequence: Lead Qualification (`vn_QualifyLead` / EXT10)

```mermaid
sequenceDiagram
    actor User
    participant JS as vn_lead_commands.js
    participant API as QualifyLead (Stage 30)
    participant PL02 as SalesGuard (Stage 10)
    participant DB as Dataverse

    User->>JS: Click "Qualify" on Contacted Lead
    JS->>JS: Validate active status & open confirmation modal
    User->>JS: Enter Opportunity Name, Close Date & Existing/New Account+Contact
    JS->>API: Invoke vn_QualifyLead (with ExpectedRowVersion)
    API->>DB: Verify Lead state/fields & RowVersion (CRM021 on mismatch)
    API->>DB: Resolve or create Account & Contact (DNC/parent checks)
    API->>PL02: Create vn_opportunity (Trusted API check passes)
    PL02-->>DB: Allow Create (Duplicate vn_originatingleadkey throws CRM005)
    API->>DB: Update vn_lead -> Inactive/Qualified + lookups + vn_qualifiedon
    API->>DB: Sync BPF via InternalWriterService (when configured)
    API-->>JS: Return AccountId, ContactId, OpportunityId
    JS-->>User: Open newly created Opportunity form
```

## 4. Transaction Sequence: Commercial Approval (`vn_ManageDealApproval` / EXT13 & WF04)

```mermaid
sequenceDiagram
    actor Rep as Sales Rep / Manager
    participant JS as vn_opportunity_commands.js
    participant EXT13 as ManageDealApproval (Stage 30)
    participant Writer as InternalWriterService
    participant WF04 as WF04 Cloud Flow (Worker)
    actor Mgr as Native Manager (vn_approver)

    Rep->>JS: Click "Submit Approval" (Total >= 50k or Disc > 10%)
    JS->>EXT13: Operation=Submit, ExpectedRowVersion
    EXT13->>EXT13: Resolve systemuser.parentsystemuserid (same-BU VN Sales Manager)
    EXT13->>Writer: Bump vn_commandsequence, create Pending vn_approvalrequest, set vn_currentapproval
    WF04->>Mgr: Real Approvals connector request to vn_approver
    Mgr-->>WF04: Approve / Reject (+ comments)
    WF04->>EXT13: Worker calls RecordDecision (RequestId, ResponderEntraId, Outcome, Comments)
    EXT13->>Writer: Verify Worker + Entra ID + snapshots, fresh RowVersion bump, update vn_result/vn_responder
```
