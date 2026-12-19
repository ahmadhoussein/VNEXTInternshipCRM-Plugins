# VNEXTInternshipCRM.Plugins (C# Server Logic)

Standalone `.NET Framework 4.6.2` repository for all Microsoft Dataverse server-side plugins, Custom APIs, guards, and local verification tests for **VNEXT Internship 2026 CRM** (kept cleanly separated from the Power Apps Solution package).

## Repository Structure

```text
VNEXTInternshipCRM.Plugins/
├── VNEXTInternshipCRM.Plugins.sln
├── ARCHITECTURE.md
├── src/VNEXTInternshipCRM.Plugins/
│   ├── Constants/          # EntityNames, StatusCodes, ErrorMessages (CRM001-CRM022)
│   ├── CustomApis/         # QualifyLead (EXT10), TransitionOpportunity (EXT11), EditOpportunityLine (EXT12), ManageDealApproval (EXT13)
│   ├── Guards/             # MasterDataValidation (PL01), SalesGuard (PL02), ActivityHistoryGuard (PL03)
│   ├── Helpers/            # PluginBase, EntityExtensions
│   └── Services/           # ValidationService, PricingService, ConcurrencyService, BpfService, InternalWriterService, SecurityService
└── tests/VNEXTInternshipCRM.Runner/
    └── Program.cs          # Local unit/domain verification tests (M3 + M4 + M5 checks)
```

## Build & Run Local Tests

```powershell
# Build Release assembly (strong-named for Dataverse Plugin Registration)
dotnet build VNEXTInternshipCRM.Plugins.sln -c Release

# Run local domain & validation test suite
dotnet run --project tests/VNEXTInternshipCRM.Runner/VNEXTInternshipCRM.Runner.csproj -c Release
```

## Deployment to Dataverse

1. Build `Release`: output assembly is `src/VNEXTInternshipCRM.Plugins/bin/Release/net462/VNEXTInternshipCRM.Plugins.dll`.
2. Open **Plugin Registration Tool (`PluginRegistration.exe`)**, connect to your Dataverse environment, and run **Update** on `VNEXTInternshipCRM.Plugins` assembly.
3. Keep this repository separate from `VNEXTInternshipCRM-Solution` — export the updated Solution from Power Apps (`pac solution export` / portal) into the Solution repository after registering/updating steps.
