# HexaControl 360: stakeholder briefing

Audience: non-technical and mixed stakeholders (Product Owner, Security, IT leadership).
Sources: `HexaControl360_Stakeholder_Status.md`, `posture-metrics-explained.md`, `backend/docs/GRAPH_PERMISSIONS.md` and the code layout. Test counts come from the status doc.

## 1. Purpose

Microsoft 365 security is spread across several admin portals: Entra, Intune, Defender, Purview and Azure. An admin has to open each one, interpret the numbers and decide what to fix first.

HexaControl 360 collects that data in one place, read-only. It shows the tenant's security posture and recommends which controls to roll out first, with prerequisites, conflicts and a readiness score. It never changes the tenant, and every recommendation needs an administrator's review.

## 2. The five Microsoft services and why they matter

| Service | What it controls | Why it's a Microsoft 365 control | What HexaControl reads |
|---|---|---|---|
| **Entra ID** (identity) | Who can sign in, how they prove it (MFA), what they can access (Conditional Access), who holds admin roles, and guest accounts | Most attacks start with a stolen or weak identity, so identity is the new perimeter. | MFA registration rate, Conditional Access policies, privileged roles, privileged accounts without MFA, inactive guests |
| **Intune** (devices) | Whether laptops and phones are managed, compliant, encrypted and up to date | A secure identity on an unmanaged or compromised device is still a risk. Intune is what lets Conditional Access say "only compliant devices". | Device compliance %, encryption, stale devices (no sync in 30 days) |
| **Defender** (threats) | Detecting and responding to attacks on endpoints, email, identity and apps | Prevention isn't enough, so you also need detection and response. Secure Score shows how well the tenant is hardened. | Open incidents, Secure Score, endpoint onboarding coverage, ASR rules |
| **Purview** (data) | Classifying, protecting and governing data: sensitivity labels, retention, DLP, external sharing, eDiscovery | Security exists to protect data, and this covers compliance and leak prevention. | Labels, external sharing, Endpoint DLP, DLP alerts, eDiscovery, cloud app alerts |
| **Azure** (cloud infrastructure) | Subscriptions, Defender for Cloud, Key Vault expiry, backup | The cloud workloads behind the business need the same governance. | Code is built, but there is no access yet |

The services depend on each other. Conditional Access in Entra needs Intune compliance. Defender detects what Intune and Entra can't prevent. Purview protects the data all of them guard. The tool's **Conflicts** and **Plan** pages exist for this reason: they show that a control in one area depends on another.

## 3. How it gives admins live data for decisions

- **Live, read-only collection.** The backend calls Microsoft Graph with read-only application permissions. Data is cached for 5 minutes, so it can lag the portals by up to that long.
- **Single view.** The Executive page has a score gauge, a ranking and a journey strip. Posture shows each workload. Click-through detail shows aggregate counts for each one.
- **Decision pages.** These are derived from real counts, for example "N privileged accounts without MFA", "N non-compliant devices" and "N inactive guests".
  - **Readiness** says whether the tenant can safely adopt a control.
  - **Conflicts** shows what a control would clash with.
  - **Plan** gives the order to roll things out in.
- **Policy Advisor (AI).** An admin types something like "we want to enforce MFA for admins". The rules engine picks the scenario and the controls. The AI only reads the request and writes the explanation. It can't invent controls, and a validator rejects any narrative with numbers that aren't in the facts. It refuses write requests and prompt injection.
- **Approvals and audit.** Approvals record a decision and an audit entry. They are simulated, and nothing is deployed.

## 4. Guardrails that matter to Security

- A guard blocks every outbound call that isn't a read. The exceptions are two read-only query endpoints (Defender hunting, Azure Resource Graph) and Purview audit searches. A test scans the code for write calls.
- Aggregates only: no user names, UPNs or device names are shown or logged.
- Microsoft Entra sign-in with three roles: Viewer, Consultant and ProductAdmin.
- If one connector fails, only that card shows an error and the rest still load.

## 5. Status by area

| Area | Status |
|---|---|
| Entra, Intune, Defender | **Live, read-only** |
| Purview | Built and tested on simulated responses. **Not verified on the real tenant.** |
| Defender for Cloud Apps | Alerts only. Shadow-IT discovery isn't built. |
| Azure | Code built, **no access yet** |
| Policy Advisor, drill-down, Executive page | Working |
| Approvals and audit | Simulated |

- **Tests:** 76 backend core tests pass. The 10 frontend tests were last run before the Purview work.
- **Content:** the catalogue has 6 scenarios and 16 controls. Only the first scenario is SME-validated. The rest are marked `draft-pending-SME`.

## 6. Pending

### Needs stakeholder decisions or action
1. Written approval from the Product Owner and Security to run against the real tenant (NFR-02).
2. **Rotate secrets.** The Azure OpenAI key and the Graph client secret were exposed in earlier sessions. Remove the unused `Application.ReadWrite.All` permission.
3. Assign Reader and Security Reader on the Azure subscription(s) to the collector app.
4. Microsoft SME review of scenarios PA-02 to PA-06.
5. Product Owner values: pilot and all-device splits, readiness scores, scoring method, privileged-role list, scope group names.
6. Provide the Cloud Apps discovery portal URL, or keep it labelled "not collected".
7. Ship decision: release with labelled sample sections, or hide them.

### Engineering
- Verify Purview on the real tenant.
- AI latency. A recommend answer takes about 15 to 18 seconds. The plan is to return the engine result in about 3 seconds and fill in the narrative afterwards.
- AI audit logging. Today only failures are logged, and the daily token cap resets on restart.
- An evaluation set of about 30 prompts.
- Per-user rate limiting.
- DLP policy configuration needs a separate PowerShell collector, because Graph has no API for it.
- Deeper Entra analysis (Conditional Access analysis, PIM permanent versus eligible split) and deeper Intune and Defender work (policy inventories, Secure Score gaps).
- A "Refresh now" button.
- A mobile and accessibility pass, a README and deployment guide, and a print report.

### Known limits
- Email protection (Defender for Office 365) has no Graph API, so it stays sample data.
- The first load of Purview audit searches can show "query running".
- Purview beta APIs may change.

## 7. Caveats to tell stakeholders about

- The tile labelled **Entra** is only the MFA registration rate. The denominator includes guests and disabled accounts, so it's lower than the real human-user rate. "Registered" also doesn't mean "enforced".
- The **Defender** tile is the tenant-wide Microsoft Secure Score, not a Defender-only measure.
- "N improvements" is a heuristic count, not a count of real findings.
- Overall score is a simple average. Purview keeps a seeded score of 54 until it's verified.
- Empty results can come from missing licences (Entra P2, Defender, Purview), not from errors.

## 8. Documentation conflict to fix before sharing

The status doc says Purview is **not verified on the tenant**. `backend/docs/GRAPH_PERMISSIONS.md` says Purview is "live since 2026-12-14" and also lists Purview as "stay on sample data". The executive briefing docx reportedly still says Purview is sample. Treat Purview as unverified until it's checked on the real tenant.

## 9. SaaS path

SaaS is feasible but needs separate work: a multi-tenant app with one-click admin consent, per-tenant data and caches, a database, Key Vault and managed identity, and billing. The phases run from closing the MVP, through foundations, multi-tenancy, a customer-facing product, and operations and billing, to enterprise trust and compliance. The sales story is read-only access, aggregate-only data and an audit trail, so those must stay intact.
