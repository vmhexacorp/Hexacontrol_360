# Azure and Purview: implementing the remaining controls

Status: guidance (not yet implemented). Written from HANDOFF.md and knowledge of Microsoft APIs. Verify beta Graph endpoints against current docs before building on them.

All access stays read-only, per the project guardrails.

## 1. Azure (code exists, only RBAC is missing)

The ARM and Resource Graph collector is already written. It needs permissions only.

### Azure portal changes
1. Subscriptions -> your subscription -> Access control (IAM) -> Add role assignment.
2. Assign **Reader** and **Security Reader** to the collector app registration's service principal (same app as `Graph:ClientId`). Repeat per subscription, or assign at a management group.
3. Microsoft Defender for Cloud -> Environment settings -> subscription: enable at least the free CSPM tier. Pricing-tier, assessment and secure-score data only exist once it is enabled.
4. Restart the `live` profile and check the Azure card on the Connectors page moves from `Error` to `OK`.

### Optional extras (all read-only)

| Control | API | Role needed |
|---|---|---|
| Defender for Cloud secure score, regulatory compliance | ARM `Microsoft.Security/secureScores`, `regulatoryComplianceStandards` | Security Reader (already assigned) |
| Azure Policy compliance | ARM `Microsoft.PolicyInsights/policyStates/latest/summarize` | Reader |
| Backup baseline | Resource Graph tables `recoveryservicesresources`, `resources` | Reader |
| Key Vault secret and cert expiry | Key Vault data plane, `GET {vault}/secrets?api-version=7.4` (attributes only) | **Key Vault Reader** (RBAC-mode vaults). Do not use Secrets User: it can read secret values. |
| Exposure (NSGs, public storage access) | Resource Graph queries | Reader |

Code changes:
- Add KQL and ARM calls in `ArmReader`.
- `ReadOnlyGuardHandler` already allows `POST .../resources` for Resource Graph.
- Add the Key Vault host to the allowlist, GET only.

## 2. Purview: no single Graph API, use several sources

| Control area | Best source | Permission / setup |
|---|---|---|
| Sensitivity labels | Graph beta `/security/dataSecurityAndGovernance/sensitivityLabels` or `/security/informationProtection/sensitivityLabels` | `InformationProtectionPolicy.Read.All`. App-only support is limited; test it. |
| Retention labels | Graph `/security/labels/retentionLabels` | `RecordsManagement.Read.All` |
| DLP, label and retention policy configuration | **Security & Compliance PowerShell**: `Get-DlpCompliancePolicy`, `Get-DlpComplianceRule`, `Get-LabelPolicy`, `Get-RetentionCompliancePolicy`. Graph has no equivalent for DLP policy config. | Certificate auth with `Exchange.ManageAsApp` app permission, plus an Entra role (Compliance Administrator or View-Only role group) on the app |
| DLP / Purview alerts and incidents | Graph `/security/alerts_v2`, `/security/incidents`, filtered by `serviceSource` | `SecurityAlert.Read.All`, `SecurityIncident.Read.All` (the latter already held) |
| Label and DLP activity volumes | Graph beta `/security/auditLog/queries` (async query, then read results) | `AuditLogsQuery.Read.All`. Purview Audit must be enabled. |
| eDiscovery cases | Graph `/security/cases/ediscoveryCases` | `eDiscovery.Read.All` |
| Insider Risk, Communication Compliance | Limited or beta | Keep as labelled sample, or manual import |
| Defender for Cloud Apps | MDCA REST API `https://<tenant>.portal.cloudappsecurity.com/api/v1`, or Graph alerts | App permission "Microsoft Cloud App Security" (`Discovery.Read.All`, `Investigation.Read`) |
| Purview Data Map / Unified Catalog | Purview account REST (Atlas) | Needs a Purview account; roles are assigned inside the Purview portal, Azure IAM alone is not enough |

### DLP and policy-config gap: read-only PowerShell collector
- Small Azure Function or Automation job that runs only `Get-*` cmdlets.
- Outputs aggregated counts and states (no user or content data) to JSON or an endpoint that `HexaControl.Connectors` reads.
- Add a test that the script contains no `Set-`, `New-`, `Remove-` or `Enable-` cmdlets, mirroring the existing Graph write-call scan.

## 3. Portal change checklist

**Entra portal: App registrations -> collector app -> API permissions (grant admin consent)**
- [ ] Add `InformationProtectionPolicy.Read.All`, `RecordsManagement.Read.All`, `AuditLogsQuery.Read.All`, `eDiscovery.Read.All`, `SecurityAlert.Read.All`
- [ ] Add `Exchange.ManageAsApp` (Office 365 Exchange Online) for the Purview PowerShell collector
- [ ] Add Defender for Cloud Apps permissions if that API is used
- [ ] Use a certificate instead of a secret for the Exchange app-only sign-in
- [ ] Remove `Application.ReadWrite.All`; rotate the shared secrets (Graph client secret, Azure OpenAI key)

**Entra roles**
- [ ] Assign the collector service principal Compliance Administrator, or add it to View-Only DLP Compliance Management and View-Only Manage Alerts role groups in the Purview portal

**Purview portal**
- [ ] Confirm Audit is turned on
- [ ] Confirm sensitivity labels are published (empty tenants return nothing)

**Azure portal**
- [ ] Reader and Security Reader at subscription or management-group scope
- [ ] Key Vault Reader if adding expiry checks
- [ ] Defender for Cloud enabled on the subscriptions

**Licensing**
- Many Purview signals (DLP, auto-labelling, Insider Risk) are only populated with E5 or Purview add-on licences. Check this before treating an empty result as a broken connector.

## 4. Suggested order
1. Azure RBAC (about 10 minutes, no code).
2. Graph-only Purview items: alerts_v2 filtered to Purview, retention labels, audit log query.
3. PowerShell collector for DLP, label policy and retention policy configuration.
4. Defender for Cloud Apps: decide with the Product Owner whether to keep it labelled sample (open decision in HANDOFF.md).

## 5. Guardrails to keep
No tenant writes; aggregate to counts only (no UPNs, names or content); isolate each connector so a 403 marks only that card `Error`; label anything without a live source as sample data.
