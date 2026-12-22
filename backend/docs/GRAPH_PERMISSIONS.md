# HexaControl 360: Microsoft Graph and Azure permissions

> Written from general knowledge. **Verify each permission against Microsoft Learn (Graph permissions reference, Defender API docs) before granting admin consent.** Always pick the narrowest permission that works.

The MVP runs on mock data, so only **Group 1** is needed now. **Group 2** is for Phase 2 live read-only collection, which needs separate Product Owner and Security approval (NFR-02).

## Group 1: App registration setup (needed now)

Delegated permissions for the admin or script that configures the app. The HexaControl app itself never holds them.

| Permission | Why |
|---|---|
| `Application.ReadWrite.All` | Expose an API scope, add app roles, add the redirect URI |
| `AppRoleAssignment.ReadWrite.All` | Assign `Viewer`, `Consultant`, `ProductAdmin` to users |
| `Directory.Read.All` or `User.ReadBasic.All` | Look up users and groups to assign |

Runtime (MVP): the SPA signs users in with `openid profile` and the API scope `access_as_user`. `User.Read` is optional. No Graph application permissions are needed.

## Group 2: Phase 2 live read-only collection (application permissions, admin consent)

| Workload | Need | Endpoint | Permission |
|---|---|---|---|
| Entra | MFA registration | `/reports/authenticationMethods/userRegistrationDetails` | `AuditLog.Read.All` (or `Reports.Read.All`) |
| Entra | Conditional Access policies | `/identity/conditionalAccess/policies` | `Policy.Read.All` |
| Entra | Permanent vs eligible roles | `/roleManagement/directory/roleAssignments`, `roleEligibilitySchedules` | `RoleManagement.Read.Directory` |
| Entra | Guests and inactivity | `/users?$filter=userType eq 'Guest'` with `signInActivity` | `User.Read.All` + `AuditLog.Read.All` |
| Entra | Groups and scope sizes | `/groups` | `Group.Read.All` (only if needed) |
| Intune | Device inventory and compliance | `/deviceManagement/managedDevices` | `DeviceManagementManagedDevices.Read.All` |
| Intune | Endpoint security prerequisites | `/deviceManagement/configurationPolicies`, `deviceCompliancePolicies` | `DeviceManagementConfiguration.Read.All` |
| Defender XDR | Incidents | `/security/incidents` | `SecurityIncident.Read.All` |
| Defender XDR | Alerts | `/security/alerts_v2` | `SecurityAlert.Read.All` |
| Defender XDR | Secure Score | `/security/secureScores` | `SecurityEvents.Read.All` |
| Defender XDR | Advanced Hunting (ASR, onboarding) | `/security/runHuntingQuery` | `ThreatHunting.Read.All` |

## Group 3: Not Microsoft Graph

| Workload | Permission | Where |
|---|---|---|
| Defender for Endpoint (onboarding coverage) | `Machine.Read.All` on the "WindowsDefenderATP" API | Entra, API permissions, "APIs my organization uses". Skip if Advanced Hunting is used instead. |
| Azure (subscriptions, Defender for Cloud, Resource Graph, Key Vault expiry, backup) | Azure RBAC **Reader** (plus Security Reader) on subscriptions, granted to a managed identity | Azure IAM, not Graph consent |
| Purview (labels, audit searches, alerts, eDiscovery) | Live since 2026-12-14: `InformationProtectionPolicy.Read.All`, `SensitivityLabels.Read.All`, `RecordsManagement.Read.All`, `AuditLogsQuery-SharePoint.Read.All`, `AuditLogsQuery-Endpoint.Read.All`, `SecurityAlert.Read.All`, `eDiscovery.Read.All` (Graph application permissions). DLP policy configuration is still not available. | Graph consent |
| Defender for Cloud Apps | Alerts via Graph `SecurityAlert.Read.All`. Discovery needs the MCAS API (`Discovery.Read.All`, `Investigation.Read`): not built yet | Graph / MCAS API |

## Rules

- **Application permissions, read-only.** No `ReadWrite` permission may appear in Group 2. A test scans the Connectors project for write calls.
- **Credentials:** managed identity or certificate. No client secrets in code, config or the repo.
- **Consent:** granting needs Privileged Role Administrator or Global Administrator. `RoleManagement.Read.Directory`, `AuditLog.Read.All` and `Policy.Read.All` read sensitive tenant data, so expect a Security review.
- **Licensing:** PIM and some sign-in activity data need Entra ID P2 (P1 for sign-in activity). Some security endpoints need Defender licences and may be beta.

## Live mode: how to run it (implemented)

Live collection covers **Entra, Intune and Defender** through Graph. Purview and Azure stay on sample data and are labelled as such.

**Application permissions to add and admin-consent** on the app registration named in `Graph:ClientId` (read-only; no `ReadWrite`):

| Permission | Used for |
|---|---|
| `AuditLog.Read.All` | MFA registration report, guest `signInActivity` |
| `Policy.Read.All` | Conditional Access policies |
| `RoleManagement.Read.Directory` | Directory role assignments |
| `User.Read.All` | Guest users |
| `DeviceManagementManagedDevices.Read.All` | Intune devices |
| `SecurityIncident.Read.All` | Defender incidents |
| `SecurityEvents.Read.All` | Secure Score |
| `Organization.Read.All` (optional) | Tenant display name |

Add them under *API permissions, Add a permission, Microsoft Graph, Application permissions*, then **Grant admin consent**. A connector whose permission is missing shows `Error` with the HTTP status on the Connectors page; the other connectors still load.

**Credential** (no secret in `appsettings.json`):

```powershell
cd backend/src/HexaControl.Api
dotnet user-secrets set "Graph:ClientSecret" "<secret value>"      # local development only
# or a certificate:  dotnet user-secrets set "Graph:CertificatePath" "C:\path\collector.pfx"
```

Create the secret under *Certificates and secrets, New client secret* (copy the **Value**, not the Secret ID). Use a certificate or managed identity for anything hosted.

**Run:** `dotnet run --launch-profile live` (sets `Connectors__Mode=Live` and `Mvp__AllowLiveConnectors=true`, keeps Entra sign-in). The startup guard still refuses Live without `Mvp:AllowLiveConnectors`.

**How scores are derived (indicative, not the seeded demo values):** Entra = MFA registration %, Intune = compliant device %, Defender = Secure Score %. Overall = average of the five workload scores (Purview and Azure from sample data). Improvements = number of gap categories flagged. Responses are cached for `Graph:CacheSeconds` (default 300).

### Added: Defender onboarding/ASR and Azure (live)

| Connector | Needs | Where to grant |
|---|---|---|
| Defender onboarding and ASR (Advanced Hunting, read-only KQL) | `ThreatHunting.Read.All` | Graph application permission + admin consent |
| Azure (subscriptions, Defender for Cloud plans, assessments, public IPs via ARM and Resource Graph) | **Reader** and **Security Reader** on each subscription | Azure portal, Subscription, Access control (IAM), Add role assignment, select the app registration. Not Graph consent. |

Both reach the platform only as counts. The read-only guard allows POST solely to `/v1.0/security/runHuntingQuery` and `/providers/Microsoft.ResourceGraph/resources` (read-only query endpoints). Azure score = healthy / total Defender for Cloud assessments. Backup baseline and Key Vault secret expiry are not collected yet (Key Vault needs the data plane).

**Remove `Application.ReadWrite.All`** from the collector app: it is a write permission and is not used.
