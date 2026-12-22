# Purview: pending items and permissions (as of 2026-12-14)

Status: the live read-only Purview connector is built (`GraphPostureSource.Purview.cs`) and passes tests against a fake Graph. It has **not** been verified against the real tenant.

## Pending in Purview

**Needs a decision or input**
1. **Defender for Cloud Apps discovery is not built.** Needs the tenant portal URL (`https://<tenant>.<region>.portal.cloudappsecurity.com`).
2. **Purview score.** Stays at the seeded 54 until the Product Owner approves a scoring method.
3. **Verification against the tenant.** Restart the `live` profile and open the Purview drawer and the Connectors page. Read any `Unavailable` finding: it names the HTTP status and the permission.

**Not built**
- DLP policy configuration (policies, rules, audit-only or enforce mode). Graph has no API for it. Needs a read-only PowerShell collector using `Exchange.ManageAsApp` with a certificate, plus a Purview role.
- Insider Risk and Communication Compliance (limited or beta APIs; stay as sample data).
- Endpoint DLP readiness row (no live source yet).
- Executive briefing .docx still says Purview is sample data.

## Permissions per API

All are Microsoft Graph **application** permissions with admin consent, except the Cloud Apps API row.

| API | Permission | Notes |
|---|---|---|
| Sensitivity labels | `InformationProtectionPolicy.Read.All`, `SensitivityLabels.Read.All` | `SensitivityLabel.Read` is delegated-only, so the app does not use it. Some beta label endpoints may not accept app-only tokens. If label status shows `Unavailable` with 403 or 400, this is the likely cause. |
| Retention labels | `RecordsManagement.Read.All` | |
| External sharing audit | `AuditLogsQuery-SharePoint.Read.All` | Purview Audit must be on; tenant needs an audit-capable licence. |
| Endpoint DLP audit | `AuditLogsQuery-Endpoint.Read.All` | Needs Endpoint DLP policies active and devices onboarded to return data. |
| DLP alerts | `SecurityAlert.Read.All` | `SecurityIncident.Read.All` is already held. |
| eDiscovery cases | `eDiscovery.Read.All` | The app may also need an eDiscovery role in Purview if the call returns 403 after consent. |
| Defender for Cloud Apps alerts | `SecurityAlert.Read.All` | No extra permission. |
| Cloud Apps discovery (not built) | `Discovery.Read.All`, `Investigation.Read` | On the separate "Microsoft Cloud App Security" API, not Graph. Add under "APIs my organization uses". |
| DLP policy config (not built) | `Exchange.ManageAsApp` plus Compliance Administrator, or View-Only DLP Compliance Management role group | Needs a certificate. |

## Caveats
- Empty results can also mean: no E5/Purview licence, Audit off, no published labels, or no active DLP policy.
- Audit searches POST a query object to `/beta/security/auditLog/queries` (reviewed exception to GET-only, allow-listed by exact path). Results are cached for `Graph:AuditCacheMinutes` (360).
- Endpoint paths and enum values (`sharePointSharingOperation`, `dlpEndpoint`, serviceSource values, the beta label path) come from Microsoft docs, not from a live call.

## Housekeeping
- Remove `Application.ReadWrite.All` from the collector app.
- Rotate the Graph client secret and the Azure OpenAI key (both were exposed earlier; see HANDOFF.md).
