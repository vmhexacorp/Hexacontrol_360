# HexaControl 360: Stakeholder status update

Date: 2026-12-14. Stage: MVP, read-only, single tenant.

## 1. Summary

HexaControl 360 reads a Microsoft 365 tenant, shows its security posture in one place, and recommends which controls to roll out first. It never changes the tenant. Every recommendation needs an administrator's review.

- **Working today:** live, read-only data from Entra, Intune and Defender. An AI-assisted Policy Advisor. Click-through detail for each workload. An executive page, readiness, conflicts, plan and audit trail.
- **Just added:** a Purview connector (labels, external sharing, Endpoint DLP, DLP alerts, eDiscovery, cloud app alerts). It is built and tested against simulated responses, but **not yet checked against the real tenant**.
- **Waiting on others:** Azure access, SME review of the policy content, Product Owner decisions, and written approval to run against the real tenant.
- **SaaS:** feasible, but it is a separate programme of work (multi-tenant sign-up, per-customer data, hosting, billing). A phased plan is in section 6.

## 2. Status by area

| Area | Status | Notes |
|---|---|---|
| Entra (identity) | Live, read-only | MFA coverage, Conditional Access, privileged roles, guests |
| Intune (devices) | Live, read-only | Compliance, encryption, stale devices |
| Defender (threats) | Live, read-only | Incidents, Secure Score, onboarding coverage, ASR rules |
| Purview (data protection) | Built, **not verified on tenant** | Sensitivity and retention labels, external sharing, Endpoint DLP, DLP alerts, eDiscovery |
| Defender for Cloud Apps | Partly built | Alerts only. Discovery (shadow IT) is not built and needs the portal URL |
| Azure | Code built, **no access yet** | Needs Reader and Security Reader roles on a subscription |
| Policy Advisor (AI) | Working | See section 4 |
| Workload drill-down | Working | Aggregate detail only; no user or device names |
| Executive page | Working | Score gauge, ranking, journey strip |
| Approvals and audit | Simulated | Approvals record a decision and audit entry; nothing is deployed |

Test status: 76 backend core tests pass. Frontend: 10 tests pass (last run before the Purview work). The Purview work did not touch the frontend.

## 3. What has been implemented

**Platform**
- .NET 10 backend, React and TypeScript frontend, Microsoft Entra sign-in with three roles (Viewer, Consultant, ProductAdmin).
- Read-only by design: a guard blocks every outbound call that is not a read. The only exceptions are two read-only query endpoints (Defender hunting, Azure Resource Graph) and, new, Purview audit searches. A test scans the code for write calls.
- Aggregates only: counts, policy names, role names, rule names. No user names, UPNs or device names are shown or logged.
- Each connector fails on its own. One missing permission marks that card as an error; everything else still loads.

**Product**
- Eight pages, including posture, readiness, conflicts, plan, connectors, audit and the Policy Advisor.
- Live Readiness, Conflicts and Plan derived from real counts (for example privileged accounts without MFA, non-compliant devices, inactive guests).
- Catalogue of six scenarios and sixteen controls. All content beyond the first scenario is marked `draft-pending-SME`.

## 4. AI work: what is implemented

The design rule: **the rules engine decides; the AI only converses.** The AI never invents controls, prerequisites, conflicts, readiness, rollout steps or tests.

| AI feature | What it does | Safeguards |
|---|---|---|
| Request understanding | Reads a free-text request and picks a catalogue scenario, asks a clarifying question, or declines | Returns only an intent and a scenario id. The engine rebuilds every structured field. Unknown id, timeout or error falls back to the deterministic result |
| Narrative | Writes the explanation, key risks and next steps for each recommended control, using the tenant's aggregate facts | A validator rejects the whole narrative if it contains any number not in the supplied facts or the user's words. Marked "AI-written, checked against catalogue" |
| Refusals | Declines write requests ("wipe all devices") and prompt-injection attempts | Verified live against the deployed model |
| Cost and abuse limits | Daily token cap per user, input length limit, trimmed history, request timeout | No prompts or completions are logged or stored in the browser |
| Config | Ships switched off (`Deterministic`); the development profile uses model with fallback | Key is in local secrets only (see pending items) |

Model: Azure OpenAI (gpt-5 deployment). Verified live: scenario mapping, refusals, clarifying questions, injection resistance. Narrative checks showed 0 validator rejections in 4 runs.

**AI pending**
- **Latency (top priority):** a recommend answer takes about 15 to 18 seconds. Plan: return the engine result in about 3 seconds and fill the narrative in afterwards (second endpoint or streaming).
- **Audit of AI calls:** the spec requires logging user, prompt hash, deployment, token counts, validator outcome and fallback. Today only failures are logged. The daily cap is in memory and resets on restart.
- **Evaluation set:** about 30 prompts (in scope, ambiguous, off-topic, injection) run against the real deployment.
- **Per-user rate limiting** on the chat endpoint.
- Feed live posture counts (never personal data) into more of the AI context.
- Later: read-only search tools for the model once the catalogue outgrows the prompt.
- Out of scope by decision: AI-originated controls.

## 5. Pending items

**Needs a decision or action from stakeholders**
1. **Written approval** from the Product Owner and Security to run against the real tenant (requirement NFR-02).
2. **Rotate secrets:** the Azure OpenAI key and the Graph client secret were exposed in earlier sessions. Remove the unused `Application.ReadWrite.All` permission.
3. **Azure access:** assign Reader and Security Reader on the subscription(s) to the collector app.
4. **Microsoft SME review** of scenarios PA-02 to PA-06 before calling them validated.
5. **Product Owner values:** Pilot and All device splits, readiness scores for draft scenarios, scoring method (today overall score is an average and Purview keeps a seeded score of 54), privileged-role list, scope group names.
6. **Cloud Apps discovery:** provide the portal URL, or agree to keep it labelled as not collected.
7. **Ship decision:** release with labelled sample sections, or hide the sample cards.

**Engineering**
- Verify the Purview connector on the real tenant and fix any permission or path differences.
- AI latency, AI audit logging and the evaluation set (section 4).
- DLP policy configuration needs a separate read-only PowerShell collector (Graph has no API for it).
- Entra depth: Conditional Access analysis, PIM permanent versus eligible split. Intune and Defender depth: policy inventories, Secure Score gaps.
- Frontend: mobile and accessibility pass on the chat, mock data for the new scenarios, README and deployment guide, print report, known-limitations document.
- Update the executive briefing document, which still says Purview is sample.
- Add a "Refresh now" button or timed refresh. Data is cached for five minutes today.

**Known limits today**
- Purview audit searches are asynchronous: the first load can show "query running".
- Email protection (Defender for Office 365) has no Graph API and stays sample data.
- Approvals are simulated. Nothing is deployed to the tenant, by design.

## 6. SaaS conversion plan

Today the app is built for one tenant, using one app registration and a local secret. Turning it into a SaaS product changes identity, data storage, hosting and operations. The phases below have no dates: sizing needs a team and priorities from you.

### Target design
- **Multi-tenant app registration.** Each customer admin grants consent to HexaControl through a one-click consent link. HexaControl then reads that customer's tenant with read-only application permissions.
- **Tenant-aware everything.** Every request, cache entry, audit entry and AI usage counter is keyed by customer tenant id. The in-memory caches and singleton Graph reader must become per-tenant.
- **Customer data in a database.** The current rule ("JSON in source control, database only when needed") is met: per-tenant overrides, an admin UI for the catalogue, rollback and many tenants all need one. Store tenant settings, consent state, snapshots, audit trail and findings history. Keep catalogue versioning.
- **Credentials.** Certificate or managed identity, secrets in Key Vault, no client secrets.
- **Hosting.** Azure-hosted API and web app, managed identity to Azure OpenAI ("Cognitive Services OpenAI User"), private networking where required.

### Phases
| Phase | Goal | Main work |
|---|---|---|
| 0. Prerequisites | Close the MVP | Verify Purview and Azure on the real tenant, rotate secrets, SME review, Product Owner decisions, AI latency fix |
| 1. Foundations | Safe to host | Key Vault, managed identity and certificate credentials, CI/CD, environments, logging and monitoring, `ICatalogueStore` abstraction, per-user rate limiting, AI audit logging |
| 2. Multi-tenancy | Many customers, one codebase | Multi-tenant Entra app, admin-consent onboarding flow, tenant registry, per-tenant caches and collectors, database, tenant isolation tests |
| 3. Product for customers | Self-service | Onboarding wizard and connector health, customer roles, per-tenant catalogue overrides, scheduled collection with history and trends, exportable report |
| 4. Operate and commercialise | Run it as a service | Plans and quotas (including AI token budgets per tenant), billing or marketplace listing, support tooling, data retention and deletion, SLAs |
| 5. Trust and compliance | Sell to enterprises | Security review and penetration test, privacy documentation (aggregate-only data, no personal data stored), data residency options, optional Microsoft marketplace and security-certification programmes |

### Risks and decisions for SaaS
- **Trust:** customers must approve broad read permissions. The read-only guard, aggregate-only data and an audit trail are the sales story; keep them intact.
- **Licence variance:** Purview, Defender and Entra P2 data depends on each customer's licences. Empty results must be explained, not shown as errors.
- **Beta APIs:** the Purview audit and label endpoints are beta in Graph, so they can change.
- **AI cost and data handling:** per-tenant quotas, no customer prompts stored, and a decision on model region.
- **Pricing model, support model and who owns customer onboarding** are open business decisions.

## 7. Feature roadmap

**Next (stabilise)**
- Purview live verification, Azure live data, faster AI answers, AI audit log, evaluation set.

**Then (deepen)**
- Conditional Access analysis, PIM split, policy inventories, Secure Score gap actions.
- DLP policy configuration through a read-only collector; Cloud Apps discovery.
- Trends over time, scheduled refresh, exportable and printable reports.
- More scenarios and controls, validated by Microsoft SMEs.

**Later (scale)**
- Multi-tenant SaaS (section 6), per-tenant catalogue, optional read-only AI search tools, partner or consultant view across customers.

## 8. Technical appendix

- Code layout: `backend/src` (Core, Infrastructure, Connectors, Api), `frontend/hexacontrol-web`, seed and catalogue data in `backend/data/seed`.
- Detailed notes: `HANDOFF.md`, `backend/docs/GRAPH_PERMISSIONS.md`, `backend/docs/LIVE_GAP_ANALYSIS_AND_PLAN.md`, `backend/docs/PURVIEW_PENDING_AND_PERMISSIONS.md`, `backend/docs/AZURE_PURVIEW_IMPLEMENTATION.md`.
- Purview permissions and per-API notes: see `PURVIEW_PENDING_AND_PERMISSIONS.md`.
