# Live Graph: Entra, Intune, Defender — status, gaps and plan

Scope: Entra, Intune and Defender only. Purview and Azure stay sample data for now.
Method: every endpoint below was called read-only (GET, plus the one hunting POST) with the collector app's real token, 2026-12-04. Only status codes were kept, no tenant data.

Current app permissions (Graph, application): `AuditLog.Read.All`, `Directory.Read.All`, `Policy.Read.All`, `SecurityIncident.Read.All`, `Application.ReadWrite.All` (must be removed).
Defender for Endpoint API (WindowsDefenderATP): **no roles**.

---

## 1. Endpoint status

### Entra — 18 working, 6 blocked

| Endpoint | Status | Used by code today | Needed for |
|---|---|---|---|
| `reports/authenticationMethods/userRegistrationDetails` | 200 | Yes | MFA %, privileged without MFA |
| `identity/conditionalAccess/policies` | 200 | Count only | CA baseline gaps (legacy auth, MFA, report-only, exclusions) |
| `identity/conditionalAccess/namedLocations` | 200 | No | CA exclusions review |
| `roleManagement/directory/roleAssignments` | 200 | Count only (misleading) | Privileged role review |
| `roleManagement/directory/roleDefinitions` | 200 | No | Classify privileged roles |
| `users` (incl. guests + `signInActivity`) | 200 | Yes (guests) | Inactive guests, user count |
| `groups` | 200 | No | Scope sizes (Finance 126, Pilot 25) |
| `policies/authenticationMethodsPolicy` | 200 | No | FIDO2 / phishing-resistant enabled? |
| `policies/authorizationPolicy` | 200 | No | Guest and consent settings |
| `policies/identitySecurityDefaultsEnforcementPolicy` | 200 | No | Baseline check |
| `auditLogs/signIns`, `auditLogs/directoryAudits` | 200 | No | Legacy-auth sign-ins, admin activity |
| `applications`, `servicePrincipals` | 200 | No | Credential expiry, risky app permissions |
| `subscribedSkus` | 200 | No | **Licence validator (Readiness page)** |
| `organization`, `domains`, `directory/deletedItems` | 200 | Org name only | Tenant summary |
| `roleManagement/directory/roleEligibilitySchedules` | **403** | No | PIM eligible assignments |
| `roleManagement/directory/roleAssignmentScheduleInstances` | **403** | No | Permanent vs eligible split |
| `policies/roleManagementPolicyAssignments` | **403** | No | PIM activation rules |
| `identityProtection/riskyUsers`, `riskDetections` | **403** | No | Risky users and sign-ins |
| `identityGovernance/accessReviews/definitions` | **403** | No | Guest access reviews (PA-03) |

### Intune — 0 working, everything blocked

All 14 calls returned 403 or 400: managed devices, device overview, compliance policies, compliance state summary, device configurations, configuration policies (beta), endpoint security intents (beta), enrollment configurations, mobile apps, app protection, Autopilot, detected apps, scope tags, WIP policies. The Intune connector therefore shows `Error` and the Intune page is sample data. The 400s on scope tags and WIP are likely the same missing permission; re-test after consent.

### Defender — 2 working, rest blocked

| Endpoint | Status | Needed for |
|---|---|---|
| `security/incidents` | 200 | Open incidents (used) |
| `security/alerts_v2` | 200 | Alert counts by severity/category (not used yet) |
| `security/secureScores`, `secureScoreControlProfiles` | **403** | Secure Score and per-control gaps |
| `security/runHuntingQuery` (POST) | **403** | Onboarding %, ASR coverage, device inventory |
| Defender for Endpoint API (`machines`, vulnerabilities) | **no roles** | Alternative to hunting |
| `security/identities/healthIssues` (beta) | 403 | Optional (Defender for Identity health) |
| `tiIndicators`, `threatIntelligence`, `attackSimulation` | 400/403/401 | Not needed for MVP |

---

## 2. Gaps against the product spec

### A. Data gaps (permission or API)
1. **Intune is fully dark** (permissions below).
2. **PIM split missing:** "11 permanent privileged-role assignments" cannot be computed. Today's "290 directory role assignments" counts every role for every principal and is not the spec metric. Needs `roleAssignmentScheduleInstances` (+ Entra ID P2) and a privileged-role list.
3. **Defender coverage missing:** onboarding %, ASR baseline, Secure Score (permissions below).
4. **Email protection policy gaps (Defender for Office 365):** no Graph API. Stay sample or manual export.
5. **Identity Protection, access reviews:** blocked; only needed for PA-02 and PA-03 depth.

### B. Functional gaps (backend logic, even where data works)
| # | Spec requirement | Live state today |
|---|---|---|
| F1 | Finding = current state + recommended state + affected scope + business impact + next action | Only `currentState` text is filled. Drill-down lacks best-practice gap and next step. |
| F2 | Posture conflicts table (3 rows) | Seed only. Needs rules over live data (permanent roles vs PIM, DLP audit vs device readiness, unmanaged download). |
| F3 | Readiness table and counters | Seed only. Should be validated from licences (`subscribedSkus`), CA state, Defender onboarding. |
| F4 | Improvement plan backlog and 30/60/90 buckets | Seed only. Should be derived from live findings by severity. |
| F5 | Advisor scope sizes (Finance 126, Pilot 25, All) and device readiness (113 ready / 13 need work) | Seed only. Needs group membership counts and device-to-user mapping. Group names must be configured. |
| F6 | Tenant summary: userCount, deviceCount, lastCollectedAt | Only name returned. |
| F7 | Workload score method | Indicative single-metric scores; overall = average. Product Owner has not approved this. |
| F8 | NFR-03 banner on every page | In live mode `syntheticData=false` hides the banner. The spec wants a banner always. Needs a "Live tenant, read-only" variant and per-workload "live / sample" badges. |
| F9 | Last-collected time per workload | Health has it; posture response and UI do not show it. |
| F10 | Unused working signals | CA detail, auth-methods policy, licences, sign-in/audit logs, app credentials are all callable but unused. |

### C. Security and operations
1. Remove `Application.ReadWrite.All` (write permission, unused).
2. The secret was shared in chat: rotate it, then prefer a certificate or managed identity for anything hosted.
3. User-secrets only works in local Development. Hosted needs Key Vault plus managed identity or certificate.
4. NFR-02: Live mode needs written Product Owner and Security approval before use on the real tenant.
5. Throttling and size: large tenants need paging limits, `$select`, and longer caching for `signIns`. Add a per-connector timeout.

---

## 3. Permissions to add (Graph, application, read-only, then admin consent)

| Workload | Permission | Unlocks |
|---|---|---|
| Intune | `DeviceManagementManagedDevices.Read.All` | Devices, compliance, encryption, stale |
| Intune | `DeviceManagementConfiguration.Read.All` | Compliance/config policies, endpoint security, enrollment |
| Intune | `DeviceManagementApps.Read.All` | Apps, app protection (optional) |
| Intune | `DeviceManagementServiceConfig.Read.All` | Autopilot (optional) |
| Defender | `SecurityEvents.Read.All` | Secure Score and control profiles |
| Defender | `ThreatHunting.Read.All` | Onboarding, ASR, device inventory (KQL) |
| Defender | `SecurityAlert.Read.All` | alerts_v2 (already readable; add for clarity) |
| Entra | `RoleManagement.Read.Directory` | PIM eligible and active schedules |
| Entra | `RoleManagementPolicy.Read.Directory` | PIM activation rules |
| Entra | `IdentityRiskyUser.Read.All`, `IdentityRiskEvent.Read.All` | Risky users (needs P2) |
| Entra | `AccessReview.Read.All` | Access reviews (needs P2) |
| Entra | `Group.Read.All`, `GroupMember.Read.All` | Scope sizes (Directory.Read.All may already cover) |
| Defender for Endpoint API (only if not using hunting) | `Machine.Read.All`, `Vulnerability.Read.All` | Machine and config assessment |

Licence caveats: PIM, Identity Protection and access reviews need Entra ID P2; Secure Score and hunting need the matching Defender licences. If a licence is missing the connector will show 403/400 and the plan below falls back to a labelled gap, not a crash.

---

## 4. Implementation plan

Estimates are developer-days after permissions exist. Each phase ends with tests and a live check against the tenant.

### Phase 0 — Azure setup (you, about 30 minutes)
- Add the permissions in section 3, grant admin consent.
- Remove `Application.ReadWrite.All`; rotate the secret; record Product Owner and Security approval for Live mode.
- Exit check: probe script returns 200 for every Intune and Defender row.

### Phase 1 — Entra depth with data that already works (2 days)
- Conditional Access analyser: legacy-auth block present, MFA required for admins, policies in report-only, risky exclusions, named locations.
- Auth methods: FIDO2 / Windows Hello / certificate enabled (phishing-resistant readiness).
- Licence validator from `subscribedSkus` (Entra P1/P2, Intune, Defender, Purview, E5) feeding Readiness.
- Privileged-role mapping from `roleDefinitions` so "privileged accounts" means directory-role holders, not `isAdmin`.
- Tenant summary: userCount, deviceCount, lastCollectedAt.
- Fix the misleading "290 role assignments" fact.

### Phase 2 — Intune live (2 days)
- Devices: enrolled, compliant, non-compliant, stale > 30 days, encryption %, OS mix.
- Compliance policy and configuration policy inventory; endpoint security profiles (ASR, BitLocker, firewall).
- Endpoint DLP prerequisites per scope: OS build, enrollment state, Defender onboarding linkage (feeds the 113 ready / 13 need work split).
- Group-to-device mapping for Finance and Pilot (group names in config).

### Phase 3 — Defender live (2 days)
- Secure Score (current/max, top control gaps).
- Hunting: device onboarding coverage, ASR rule coverage and "missing baseline" via secure-configuration assessment, plus incident and alert counts by severity.
- Keep email protection (MDO) as sample or manual import, labelled.

### Phase 4 — Findings, conflicts, readiness, plan, advisor from live data (4 days, the core of the product)
- Control catalogue mapping: each live metric becomes a `Finding` with controlId, recommended state, affected scope, business impact, next action (spec F1).
- Conflict rules: permanent roles vs PIM, Endpoint DLP audit vs unready devices, unmanaged-device download vs CA session controls (F2).
- Live Readiness validator and counters from licences, CA, onboarding (F3).
- Plan generator: backlog and Do Now / 30 / 60 / 90 buckets from finding severity (F4).
- Advisor context: scope sizes and device readiness from groups and Intune (F5). PA-02 and PA-03 remain draft-pending-SME.
- Scoring: implement the method the Product Owner approves (F7).

### Phase 5 — UX, hardening, deploy (2 days)
- Frontend: per-workload live/sample badge, last-collected time, connector error panel, "Live tenant, read-only" banner replacing the synthetic one (F8, F9).
- Hardening: per-connector timeout, retry limits, longer cache for heavy endpoints, telemetry that logs only counts, test that logs contain no UPNs.
- Hosting: Key Vault, certificate or managed identity, no secrets in config.
- Tests: golden tests with recorded fake Graph responses per workload; keep the no-write scan and read-only guard tests.

Total: about 12 developer-days, with Phase 0 on your side first.

---

## 5. Decisions needed from the Product Owner
1. Overall and workload score method (replace averages? weights?).
2. Group names for Finance and Pilot scopes.
3. Privileged-role list (which directory roles count).
4. Whether to ship Live mode with sample Purview/Azure/MDO data labelled, or hide those cards.
5. Written approval for Live mode on the real tenant (NFR-02).
