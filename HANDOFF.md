# HexaControl 360: handoff summary (as of 2026-12-05)

Read this first in a new session. Specs live in the `hexacontrol-mvp-spec` skill (`~/.claude/skills/hexacontrol-mvp-spec/SKILL.md`); this file records what has been built and what is pending.

## Stack and layout
- Backend `backend/` (.NET 10): `HexaControl.Core` (engine, models, chat orchestrator), `.Infrastructure` (seed loader, audit, Azure OpenAI client, DI), `.Connectors` (read-only Graph), `.Api` (minimal API). Tests in `backend/tests` (Core 63, Api 31).
- Frontend `frontend/hexacontrol-web` (React + TS + Vite + TanStack Query + MSAL). 8 routed pages. Tests: vitest (9).
- Catalogue and seed data: `backend/data/seed/*.json` (JSON in source control; no database, by decision).
- Run: API profile `live` (Development env, Entra auth, Live connectors) on http://localhost:5023. Frontend `.env.local` has `VITE_API_BASE=http://localhost:5023`, `VITE_USE_MOCK=false`. `npm run dev:mock` uses the in-browser mock.
- A running API locks the DLLs: build/test from a copy (`robocopy` without bin/obj) or stop the API first.

## Done
1. **Existing MVP** (pre-dating this work): 8 pages, deterministic `AdvisorEngine`, read-only Graph connectors for Entra/Intune/Defender with live scope sizes, simulated approvals with audit, seed-driven posture/readiness/plan. See `backend/docs/LIVE_GAP_ANALYSIS_AND_PLAN.md` for live-data status (Entra mostly working; Intune all blocked; Defender mostly blocked at that time; re-verify).
2. **Spec updated** (user-level skill copy only, not the plugin copy under `plugins/synced`): guardrail rewritten ("engine deterministic, LLM only converses"), "Advisor LLM configuration" section, "Catalogue storage" decision (JSON now; DB only for admin UI / per-tenant overrides / rollback / hundreds of controls), LLM-originated controls out of scope.
3. **LLM layer (backend)**:
   - `Core/AdvisorChat.cs`: `AdvisorChatService`, `AdvisorLlmOptions`, `IAdvisorLlm`, `ChatRequest/ChatResponse`. Model only returns `{intent: recommend|clarify|out_of_scope, scenarioId, summary, clarifyingQuestion}`; engine rebuilds every structured field. Unknown id, timeout, error or bad intent falls back to the deterministic result (`source: "fallback"`). `Mode=Llm` surfaces errors (503). Per-user daily token cap (429), input length limit, history trimmed to N user/assistant turns, no prompt/completion logging.
   - `Infrastructure/AzureOpenAiAdvisorLlm.cs`: REST client for Azure OpenAI chat-completions (gpt-5: `max_completion_tokens`, `reasoning_effort`, strict `json_schema` with scenario-id enum + "none", no tools, user text wrapped in `<user_request>`). Endpoint is normalised to scheme+host (a trailing `/openai/v1` is accepted). Auth: API key header or `DefaultAzureCredential`.
   - `POST /api/advisor/chat` (Viewer role). `AddAdvisorLlm` validates config at startup (https endpoint, deployment, key when not using managed identity).
   - Config section `AdvisorLlm` in `appsettings.json` (default `Mode: Deterministic`, ships dark); `appsettings.Development.json` sets `LlmWithFallback`. Resource: `https://hexacontrol-advisor.openai.azure.com/`, deployment `gpt-5`. API key and `UseManagedIdentity=false` are in **user-secrets** (Development only). A test asserts no ApiKey in appsettings.
   - Verified live against gpt-5: scenario mapping, write-request refusal, clarifying question, prompt-injection refusal.
4. **Catalogue expanded** (all `draft-pending-SME`, no invented numbers): PA-04 Block legacy auth, PA-05 Compliant devices, PA-06 Label sensitive data; 8 new controls (ENT-LEG-01, ENT-MFA-01, DEF-SIGNIN-01, INT-CMP-02, ENT-CA-03, DEF-DEV-01, PUR-LBL-02, PUR-DLP-02). Tests relaxed from "3 scenarios" to catalogue count.
5. **Frontend chat**: `pages/Advisor.tsx` is a conversation (`useAdvisorChat`), form clears after send (`clearOnSubmit`), "AI-generated summary" badge, "Deterministic fallback" badge, clarify question, out-of-scope list, `AdvisorOutput` card per answer, error messages for 400/429/503. Fixed duplicate React key (PA-06 has two Purview recs; `Recommendation.controlId` added to the type). `mock.ts` has `/advisor/chat` mirroring Deterministic mode (still only PA-01..03).

6. **Narrative (second LLM call)**, added after the first UI review showed the cards were static catalogue text:
   - `Core/AdvisorChat.cs`: `NarrationPrompt`, `NarrationContext.Render` (the exact grounding text), `NarrativeGuard` (controlId filter, length caps, rejects the whole narrative if any digit or spelled-out number is not in the grounding text/user words/history), `AdvisorChatService.TryNarrateAsync` (non-fatal, adds `Narrative` to `ChatResponse`). Aggregate posture facts for the touched workloads are included as grounding.
   - `AzureOpenAiAdvisorLlm.NarrateAsync` (strict schema, controlId enum from the engine result). Config: `MaxNarrationTokens` 3000, `NarrateRecommendations` true, `SelectionReasoningEffort` minimal (selection call), `ReasoningEffort` low (narration), `TimeoutSeconds` 45.
   - Frontend: `AdvisorOutput` takes `narrative`; shows AI explanation per control (catalogue text under a `<details>`), "Key risks" and "Suggested next steps" with an "AI-written · checked against catalogue" pill; `Advisor.tsx` leads with `narrative.summary`.
   - Verified against gpt-5: answers differ by scope/wording and use tenant facts; 0 guard rejections in 4 runs. Tests: Core 74, frontend 10.
   - **Known issue: latency.** Recommend path takes about 15-18 s (narration is ~12-15 s; selection a few s). Clarify once took 12 s. Out-of-scope ~2 s.

## Pending / next
**Needs the user**
- Rotate the Azure OpenAI key (it was pasted into chat) and re-run `dotnet user-secrets set "AdvisorLlm:ApiKey" ...` in `backend/src/HexaControl.Api`. Also the Graph client secret was printed once in tool output; consider rotating.
- Microsoft SME review of PA-02..PA-06 content before calling it validated; Product Owner values for placeholders (Pilot/All device splits, readiness scores for draft scenarios, whether overall score 72 becomes a weighted calculation).
- Hosted environment: use Managed Identity with role "Cognitive Services OpenAI User" instead of a key; put secrets in Key Vault.

**Engineering backlog (suggested order)**
1. Verify the chat in the browser end to end (restart API with `live` profile; type free text, not a chip) and fix any UI polish (layout of thread, scroll, mobile 320px, axe on the chat view).
2. Decide whether chips should bypass the LLM (currently they go through it: one model call per click).
3. **Latency (top priority)**: make it progressive. Return the engine result + selection immediately (about 3 s) and fetch the narrative from a second endpoint (e.g. `POST /advisor/narrate`) so the card fills in; or stream (SSE). Also try shorter narration output / `minimal` effort and compare quality.
4. Audit LLM calls: spec says log user oid, prompt hash, deployment, token counts, validator outcome, fallback yes/no. Currently only a warning log on failure (hashed user id, exception type) and no success audit. Daily token cap is in-memory (resets on restart, not shared across instances).
5. Per-control action text in the catalogue so the model could compose across scenarios later; then add read-only tools (`search_controls`, `get_posture_summary`) and keep the validator. Not needed until the catalogue outgrows the prompt. Consider an `ICatalogueStore` abstraction (spec mentions it; not yet created) and a DB only per the rule above.
6. Feed live posture aggregates (counts only, no PII) into the prompt so summaries cite the tenant's real gaps; keep numbers out of the model-written text unless supplied by the engine.
7. Eval set (~30 prompts: in scope, ambiguous, off-topic, injection) run against the real deployment, asserting intent/scenario/refusal rather than wording. Add rate limiting per user on `/advisor/chat`.
8. Frontend: mock catalogue/keywords for PA-04..06; show catalogue version / source list in the chat card; update README/seed-data guide/known limitations for the LLM mode; spec mentions a print report, deployment guide and known-limitations doc as deliverables.
9. Existing live-data plan items (Intune live, Defender live, findings/conflicts/readiness from live data): see `backend/docs/LIVE_GAP_ANALYSIS_AND_PLAN.md` phases 0-5 and section 5 decisions.
10. Housekeeping: `catalogue.json` PA-01/PA-02 draft names contain garbled dash characters (mojibake, pre-existing); `catalogue.json` was re-serialised with 2-space indent when scenarios were added.

## Microsoft Graph and Azure live data: status (read from code and docs, 2026-12-05)

Detail lives in `backend/docs/LIVE_GAP_ANALYSIS_AND_PLAN.md` (endpoint probe results dated 2026-12-04, gaps F1-F10, phases 0-5, Product Owner decisions) and `backend/docs/GRAPH_PERMISSIONS.md` (permissions and how to run Live mode). The probe results predate the Defender hunting and Azure code, so **re-check current permission state on the Connectors page (or re-probe) before relying on the tables below.**

### How live mode works
- Run profile `live` (`Connectors__Mode=Live`, `Mvp__AllowLiveConnectors=true`, Auth Entra). Startup refuses Live without `Mvp:AllowLiveConnectors` (NFR-02: needs written Product Owner + Security approval for the real tenant).
- Code: `HexaControl.Connectors/Graph/` (`GraphPostureSource.cs` main collector, `GraphReader.cs` incl. `ArmReader`, `GraphOptions.cs`, `GraphServiceCollectionExtensions.cs`); `ReadOnlyGuardHandler` allows only GET plus POST to `/v1.0/security/runHuntingQuery` and `/providers/Microsoft.ResourceGraph/resources`; a test scans the Connectors project for write calls. `Core/Live.cs` holds `ILivePostureSource`/`LiveSnapshot`; `DemoService` overlays live data on the seed (workloads with no live data keep sample facts and say so).
- Credential: client secret from user-secrets (`Graph:ClientSecret`, local Development only) or `Graph:CertificatePath`. `Graph:ClientId` is the same app registration as the API (`AzureAd:ClientId`): confirm that is intended. Results are aggregated to counts only (no UPNs/names), cached `Graph:CacheSeconds` (300). Each workload is isolated: a 403 marks that connector `Error` with the HTTP status and the rest still load.

### Covered by the Graph code today
| Area | What is collected | Derived output |
|---|---|---|
| Entra | `reports/authenticationMethods/userRegistrationDetails` (MFA %, privileged without MFA), CA policies (count enabled/total), `roleManagement/directory/roleAssignments` (count only), `subscribedSkus` (licences), guest `signInActivity` (inactive > 90 days), org name | Entra score = MFA %, facts, priority "Privileged identity protection" |
| Intune | `deviceManagement/managedDevices` (compliant/non-compliant, encrypted %, stale > 30 days) | Intune score = compliant %, facts, priority "Device compliance" |
| Defender | `security/incidents` (open, high), `secureScores`, Advanced Hunting KQL for onboarding coverage and ASR events | Defender score = Secure Score %, facts, priority "Defender incidents" |
| Azure (ARM + Resource Graph) | subscriptions, Defender for Cloud pricing tiers, assessments healthy/unhealthy, public IP count, resource count | Azure score = healthy assessments % (code exists, **not configured, see below**) |
| Scopes | `users/$count` (all enabled members) and group member counts for `Graph:ScopeGroups` | Advisor scope sizes (device splits stay null: no user-to-device mapping) |
| Derived | `BuildConflicts` (privileged no MFA, role assignments, non-compliant devices vs CA, Intune vs Defender coverage, stale devices, inactive guests), `BuildReadiness` (CA, privileged MFA, Defender signal, Intune compliance, licence rows for Entra P2 / Intune / MDE), `BuildPlan` (backlog + Do Now/30/60/90 buckets, bucket rules are unapproved placeholders) | Live Posture, Conflicts, Readiness, Plan pages |

Permissions the code expects (application, read-only, admin consent): `AuditLog.Read.All`, `Policy.Read.All`, `RoleManagement.Read.Directory`, `User.Read.All`, `DeviceManagementManagedDevices.Read.All`, `SecurityIncident.Read.All`, `SecurityEvents.Read.All`, `ThreatHunting.Read.All`, optional `Organization.Read.All`; Group read for scope groups.

### Azure API: NOT configured yet
- Code is written, but the collector app has no Azure RBAC. Until it does, the Azure connector reports `Error` ("No Azure subscriptions visible: grant the app Reader and Security Reader on a subscription") and the Azure card shows sample data.
- To do (Azure portal, not Graph consent): Subscription -> Access control (IAM) -> add role assignment **Reader** and **Security Reader** to the collector app registration (service principal) on each subscription to read; confirm Defender for Cloud is enabled there. Then re-run `live` and check the Connectors page.
- Not collected even then: backup baseline and Key Vault secret expiry (Key Vault needs the data plane), exposure validation beyond public IP counts. Hosted deployments should use a managed identity instead of a secret.

### Graph work still pending
1. **Re-probe permissions** (the 2026-12-04 probe: Intune all 403/400, Defender secure score/hunting 403, PIM/Identity Protection/access reviews 403). Grant the missing permissions listed in the gap doc section 3, admin-consent, **remove `Application.ReadWrite.All`**, rotate the collector secret (it was shared in chat), then re-test every endpoint.
2. **Configure scope groups** `Graph:ScopeGroups:finance` / `:pilot` (not set; UI shows "sample: set Graph:ScopeGroups:finance" labels). Needs group names from the Product Owner. Device readiness split (113 ready / 13 need work) needs a user-to-device mapping: still missing.
3. **Phase 1 Entra depth** (unused but callable data): CA analyser (legacy-auth block, MFA for admins, report-only, exclusions, named locations), authentication-methods policy (FIDO2 / phishing-resistant readiness), privileged-role classification from `roleDefinitions` (today "role assignments" counts every role and is misleading), PIM permanent vs eligible split (needs `RoleManagement.Read.Directory` + Entra ID P2), tenant summary (userCount, deviceCount, lastCollectedAt).
4. **Phase 2 Intune depth**: compliance/config policy inventory, endpoint security profiles (ASR, BitLocker, firewall), Endpoint DLP prerequisites per scope.
5. **Phase 3 Defender depth**: Secure Score control gaps, ASR baseline coverage, alerts_v2 by severity; email protection (MDO) has no Graph API (keep sample or manual import, labelled).
6. **Phase 4 core product gaps**: Finding model with recommended state, affected scope, business impact, next action (F1); only `currentState` is filled today. Live conflict, readiness and plan rules exist but are basic; Purview-dependent rows (Endpoint DLP, cloud app governance) have no live source and are omitted from live readiness. Workload scoring method (F7) is not approved (indicative single metrics, overall = average).
7. **Phase 5 UX/hardening**: per-workload "live / sample" badge, last-collected time (F9), "Live tenant, read-only" banner replacing the synthetic one (F8), per-connector timeout/retry, longer cache for heavy endpoints (`signIns`), logs with counts only (test that logs contain no UPNs), golden tests with recorded fake Graph responses, Key Vault plus certificate/managed identity for hosting.
8. **Purview and Defender for Cloud Apps**: no live connector (API coverage limited); remain sample data. Decide with the Product Owner whether to keep them labelled sample or hide the cards.
9. **Link to the LLM advisor**: the narration call already receives aggregate posture facts for the touched workloads; once Intune/Defender/Azure go live those facts become real tenant numbers automatically. Facts containing "Sample data" text pass through to the model, so keep that wording accurate.

Product Owner decisions still open (from the gap doc): score method, scope group names, privileged-role list, ship Live with labelled sample Purview/Azure/MDO or hide, written approval for Live on the real tenant.

## Guardrails to keep (from the spec)
No tenant writes or "Deploy" buttons; synthetic/live banner on every page; admin review required on every output; the LLM never originates controls, prerequisites, conflicts, readiness, rollout or tests; no secrets, prompts or completions in logs or browser storage; seed/catalogue content marked `draft-pending-SME` until validated.

---

## Update 2026-12-09: Executive page, workload drill-down, navigation

Added after the summary above. Nothing above was changed. Progress on earlier pending items is noted at the end of this section.

### Executive page (`frontend/hexacontrol-web/src/pages/Executive.tsx`)
- Removed: "Run CEO demo" button, "Priority improvements" panel, "Why customers need this" panel.
- Added **Posture at a glance** (SVG gauge for overall score, open-improvement total, strongest and weakest workload), **Focus ranking** (workloads lowest to highest score) and a four-step **How it works** strip (Observe, Analyze, Prioritize, Approve). All computed from `GET /api/posture`, no new endpoint.
- Styles: `.insights`, `.gauge-*`, `.rank-row`, `.journey*` in `src/styles/app.css`.
- The Priority improvements table still exists on `/report` and in `backend/src/HexaControl.Api/ExecutiveReport.cs`. Left on purpose.
- Executive test: score `72` now appears in both the hero and the gauge, so the test uses `findAllByText`.

### Navigation
- Removed the **Exact Architecture** page (route `/architecture`, `Architecture.tsx`, `ArchitectureDiagram.tsx`, nav entry). The spec lists it as HC-08, so update the spec/README if they still mention it.

### Workload drill-down (click a workload card)
Goal: show the detail behind each consolidated fact, from the live APIs.

**API contract** (backward compatible): `GET /api/posture/{workload}` still returns `Finding[]`. `Finding` gained optional fields `status`, `source`, `detail`, `collectedAt`; the existing `recommendedState`, `affectedScope`, `businessImpact`, `nextAction` are now populated for live data.
- `status`: `Healthy | Attention | Critical | Unavailable | Info | Sample`.
- `detail`: `{ metrics[], breakdowns[], tables[] }` (types in `Models.cs` and `src/api/types.ts`).

**Backend**
- `HexaControl.Core/Models.cs`: `Finding`, `FindingDetail`, `DetailMetric`, `DetailBreakdown`, `BreakdownItem`, `DetailTable`.
- `HexaControl.Core/Live.cs`: `LiveWorkload.Findings` (same order as `Facts`). Facts are derived from the findings so card text and drawer cannot drift.
- `HexaControl.Core/DemoService.cs` `FindingsAsync`: returns live findings stamped with the snapshot `CollectedAt`; otherwise facts marked `Sample`.
- `HexaControl.Connectors/Graph/GraphPostureSource.cs` is now `partial`. Collectors for Entra, Intune, Defender and Azure moved to `GraphPostureSource.Workloads.cs`, with helpers `Fd`, `Unavail`, `Bd`, `Top`, `Nice`, `HuntRows`, `ArgRows`.
- Extra reads (all GET, plus the two already-allowed read-only POST query paths): more `userRegistrationDetails` fields, Conditional Access `displayName/conditions/grantControls`, `roleManagement/directory/roleDefinitions`, `security/secureScoreControlProfiles`, more Advanced Hunting and Resource Graph queries. No new write calls; `ReadOnlyGuardHandler` unchanged.
- Failure isolation: each secondary call is wrapped separately. A denied call yields an `Unavailable` finding naming the missing permission; the rest of the workload still loads.

**Privacy rule (important):** detail is aggregate only: counts, age buckets, policy names, role names, control names, rule names. No UPNs, user names or device names (NFR-06). Per-user/per-device lists were deliberately not built. If wanted, treat as a design decision: Consultant role only, never logged, never sent to the AI advisor.

**Frontend**
- `src/components/WorkloadDrawer.tsx` rewritten: score header, Live/Sample banner with collected time, status filter chips, Expand/Collapse all, expandable finding cards (metrics, guidance grid, bar breakdowns, tables, source footer). Section headings are `h3` under the dialog `h2` (axe heading-order).
- `src/api/mock.ts`: `mockDetail` gives entra-1 and defender-1 full detail so mock mode can demo the layout; everything else is `Sample`.
- Styles: `.dw-*` classes and a wider drawer (`dialog.drawer`) in `app.css`.

### Data refresh interval
- Backend caches live data for `Graph:CacheSeconds` (300, in `backend/src/HexaControl.Api/appsettings.json`). The first request after expiry re-reads Graph/ARM; nothing runs in the background.
- Frontend does not poll (`refetchOnWindowFocus: false`, default `staleTime`); it refetches on page load or when the drawer opens.
- Readiness **Validate** and Plan **Generate** bypass the cache (`RefreshAsync`).

### Verification (2026-12-09)
- `dotnet test backend/tests/HexaControl.Core.Tests`: 74 passed.
- Frontend: `tsc --noEmit`, `vitest run` (10 passed), `vite build` OK.
- Not verified: the drawer against the real tenant, and the Api integration tests (the running API locked its build output).

### Progress on earlier pending items
- "Graph work still pending" item 6 (Finding model with recommended state, affected scope, business impact, next action): done for live Entra, Intune, Defender and Azure findings; Purview and seed data remain `Sample` with `currentState` only.
- Item 7 (per-workload live/sample badge, last-collected time): done in the drill-down drawer (banner plus `collectedAt`). The page-level banner is a separate item.
- Items 3 to 5 (Entra/Intune/Defender depth): partly covered as read-only detail (CA policy table, role names, Secure Score actions, ASR table). The CA analyser rules, PIM split and policy inventories are still open.

### Open items from this update
- Restart the backend API to pick up the new findings code; rebuild the frontend (`dist` is stale).
- Decide whether to add a "Refresh now" button or timed auto-refresh.
- Decide whether to remove Priority improvements from `/report` and `ExecutiveReport.cs`.
- Decide on entity-level (per user/device) detail; see the privacy rule above.

### Executive briefing document (2026-12-09)
- `docs/HexaControl360_Executive_Briefing.docx` (12 pages, Letter): CEO-level summary, capabilities, how the app connects to Microsoft, Graph/Azure API table, three flow diagrams (architecture, click-to-insight, Policy Advisor), security and governance, status, demo script, decisions needed, glossary.
- It states current facts: Entra/Intune/Defender live read-only; Azure connector built but needs Reader + Security Reader; Purview sample. Update the document if those change (for example once Azure access is granted).
- Source for regeneration is in the Claude scratchpad only (`doc/build.js`, `doc/diagrams.js`), not in the repo. Ask to regenerate it, or edit the .docx directly.

---

## Update 2026-12-14: Purview live connector (read-only)

**Code**: `backend/src/HexaControl.Connectors/Graph/GraphPostureSource.Purview.cs` (new), wired in `GraphPostureSource.CollectAsync` as connector `Purview` (matches the seed connector name). Findings `purview-1..8` feed the existing workload drawer; no frontend change.

| # | Finding | Endpoint | Permission |
|---|---|---|---|
| 1 | Sensitivity labels (count, active, sub-labels, label names) | beta `security/dataSecurityAndGovernance/sensitivityLabels`, fallback beta `security/informationProtection/sensitivityLabels` | InformationProtectionPolicy.Read.All / SensitivityLabels.Read.All |
| 2 | Retention labels | `security/labels/retentionLabels` | RecordsManagement.Read.All |
| 3 | External sharing events, 7 days | beta audit query, record type `sharePointSharingOperation` | AuditLogsQuery-SharePoint.Read.All |
| 4 | Endpoint DLP events, 7 days | beta audit query, record type `dlpEndpoint` | AuditLogsQuery-Endpoint.Read.All |
| 5 | Purview DLP alerts (+ linked incident count) | `security/alerts_v2` serviceSource `dataLossPrevention` | SecurityAlert.Read.All |
| 6 | eDiscovery cases (counts by status; case names NOT read) | `security/cases/ediscoveryCases` | eDiscovery.Read.All |
| 7 | Defender for Cloud Apps alerts | `security/alerts_v2` serviceSource `microsoftDefenderForCloudApps` | SecurityAlert.Read.All |
| 8 | Cloud app discovery | NOT collected (Info finding) | Discovery.Read.All / Investigation.Read |

**Decisions and caveats**
- **Audit queries are asynchronous.** `POST /beta/security/auditLog/queries` creates a server-side query object, so it is a reviewed exception to "GET only": allow-listed by exact path in `ReadOnlyGuardHandler`, reuses `QueryAsync` (the single-`HttpMethod.Post` test still holds). First load waits about 8 s, then shows "audit query running" and fills in on a later refresh. Results are kept in memory for `Graph:AuditCacheMinutes` (360). Records are counted by operation only; UPNs, IPs, files and sites are never read. Counting stops at 10,000 records.
- **Defender for Cloud Apps**: Discovery.Read.All and Investigation.Read belong to the MCAS API (resource 05a65629-4c1b-48c1-a78b-804c4abdd4af), which needs the tenant portal URL and POST list calls on a second host. Not built. Alerts come through Graph instead. Needs a Product Owner decision / portal URL (`Graph:CloudAppsPortalUrl`, not yet a real option).
- **Score**: Purview `Score` is null on purpose (no approved scoring method), so the seeded 54 is still shown on the card. Improvements = number of Attention/Critical findings. Facts and drawer are live.
- Readiness gets a "Sensitivity labels" row; Plan gets DLP-alert and external-sharing items.
- Whole connector reports `Error` only when every source fails (for example no credentials or no consent).
- **Not verified against the real tenant.** Endpoint paths and enum values (`sharePointSharingOperation`, `dlpEndpoint`, serviceSource values, sensitivity-label path, app-only support for beta label endpoints) come from Microsoft docs and tests with a fake Graph. Restart the `live` profile, open the Purview drawer and the Connectors page, and read any `Unavailable` finding: it names the HTTP status and permission. Empty results can also mean no E5/Purview licence, Audit off, or no published labels.
- Tests: Core 76 passed (2 new Purview tests, including one that checks no UPN reaches findings). Api tests and the frontend were not re-run.
- Still open: Purview DLP policy configuration (needs the PowerShell collector, see `backend/docs/AZURE_PURVIEW_IMPLEMENTATION.md`), Insider Risk, Communication Compliance; refresh the executive briefing .docx (it says Purview is sample).


## Update 2026-12-22: Policy Advisor phases 1-4, plain-language screens, live-load performance, release zip

Product direction from the owner: they are not an Entra/Intune/Defender expert and want CEO-level, plain-language UX on every screen. Security instruction that applies to all work: **read-only tools only, no tenant writes, no PII or secrets sent to the AI, grounded numbers, tenant/tool text treated as untrusted, everything audited.** The project is not a git repo and nothing has been committed.

### 1. Executive page and CEO readability (done)
- Scores rewritten in plain language; Executive page redesigned; workload detail opens as an inline panel instead of a drawer; the demo/live banner reworded.
- Policy draft and impact preview are now dynamic (driven by the selected scenario, scope and mode), not static text.

### 2. Policy Advisor, chat-first (Phases 1-4, done)
- **Engine**: deterministic `AdvisorEngine` over `data/seed/catalogue.json` (10 scenarios, 25 controls). `NarrativeGuard` checks that every number in model text is grounded in engine output. Three answer tiers.
- **LLM**: Azure OpenAI `gpt-5` (resource `hexacontrol-advisor`, managed identity). Config section `AdvisorLlm` (default `Deterministic`; `LlmWithFallback` in Development). Agent loop uses **read-only, allow-listed tools** only (`AgentEnabled`, default false).
- **Guidance library** (`data/seed/guidance.json`): only https `*.microsoft.com` links. Suggestions endpoint. Golden evaluation set of 52 cases (the live model eval is opt-in and skipped by default).
- **Change-request approval workflow (Phase 4)**: server rebuilds the `ChangePackage` and signs it with a SHA-256 hash; separation of duties (`Approvals:AllowSelfApproval` is Development only, startup refuses it elsewhere); idempotent resubmit; pending cap of 5 per user (`MaxPendingPerUser`); hash-chained JSONL audit (`data/audit.jsonl`) with `GET /audit/verify`; requests stored in `data/changes.jsonl`. Endpoints `/changes*`. Files: `ChangeRequests.cs`, `JsonLinesChangeRequestStore.cs`, `JsonLinesAuditStore.cs`, `Endpoints.cs`, `Program.cs`.
- Nothing applies a change to the tenant: approval records a human decision only.

### 3. Frontend screens improved (all in `frontend/hexacontrol-web/src`)
| Screen | What changed |
|---|---|
| Advisor (`pages/Advisor.tsx`, `components/AdvisorOutput.tsx`) | Dropdowns renamed "Which people does this cover?" / "Rollout style" with hints. Generate/Preview buttons removed: draft and impact auto-run. Sections "The policy, step by step" and "Who this would affect". "Send for approval" (admins only) with a note (max 500 chars, no personal data). Admins see an amber note when a scope is example data (`Graph:ScopeGroups:<id>` not set). |
| Approval (`pages/Approval.tsx`) | "Approvals: a person signs off every change": 3-step explainer, status filters with counts, empty state linking to the advisor, plain card headings, decision notice, "Request change" needs a 5+ character reason, withdraw only for own requests, audit trail with Verify badge. Demo package labelled "Example approval (for demonstration only)". |
| Readiness (`pages/Readiness.tsx`) | "Are we ready to turn protections on?": plain names and "why" lines, verdict "Start here", counters Ready / Missing requirements / Rule clashes, button "Run the check". |
| Plan (`pages/Plan.tsx`) | "What to fix first, and in what order": risk/status tiles, grouped by Do now / 30 / 60 / 90 days, risk filter, "Start here". The "Plan the fix with the advisor" link pre-fills and **auto-runs** the advisor via a `FIX` regex map (privileged admins/MFA, legacy auth, non-compliant devices, guests). Unmapped items (incident triage, Conditional Access not enforced, Defender onboarding) have no link yet: needs an SME-written scenario. |
| Onboarding (`pages/Onboarding.tsx`) | Retitled "Connections: where our data comes from" (one-time setup and health page, read-only). Card per source with "What we read / What it unlocks / What to do", setup progress inferred from connector health. "Try a sample connection" only when data is synthetic. |

Other frontend changes: `api/types.ts` (change-request types, `Decision` extended, `ScopeOption` now has optional `devicesReady` / `devicesNeedingRemediation`, which fixed a `tsc -b` build error), `api/hooks.ts` (`useChanges`, `useSubmitChange`, `useChangeDecision`, `useWithdrawChange`, `useAuditVerify`), in-memory mock for the change flow in `api/mock.ts`, React Query `staleTime` 60 s in `app/providers.tsx`, styles appended to `styles/app.css`.

### 4. Live-data slowness: diagnosis and fixes
- **Symptom**: every page took 20-30 s to load. First cause of "sample data only" was operational: the API was started with the default `http` launch profile (mock data, dev auth). **Real data needs `--launch-profile live`.**
- **Measured** (user's API log): `Collected Purview in 31808 ms. Live collection finished in 32011 ms.` Purview was ~99% of the wait; Entra/Intune/Defender/Azure were fast.
- **Fixes** (backend, `HexaControl.Connectors/Graph`):
  - `GraphPostureSource.GetSnapshotAsync` is stale-while-revalidate: serves the cached snapshot, starts one background refresh when expired (single-flight, 3 min timeout); only the very first call waits.
  - The five connectors collect in parallel (`Task.WhenAll`, fixed result order). Shared maps are `ConcurrentDictionary`.
  - `GraphPostureSource.Purview.cs`: all Purview calls run concurrently (audit branch, sensitivity labels, retention labels, DLP alerts, eDiscovery, MCAS alerts). The audit branch still waits ~8 s on a cold start when the audit queries are not ready; later loads reuse the 6-hour audit cache.
  - `LiveWarmup.cs` (new `BackgroundService`, registered in `Program.cs`) fills the snapshot at startup.
  - Timing logs: `Collected {Connector} in {Ms} ms`, `{Connector} failed after {Ms} ms`, `Live collection finished`, `Slow call: {Path}` (over 1500 ms, path only), plus 429/5xx retry logs (`RestReader.Log`).
- **Not verified**: the parallel Purview change has not been timed against the real tenant (expected cold start roughly 12-15 s, then instant). Graph throttling behaviour under parallel load is untested. After restarting the live profile, check the `Collected ...` lines; if still slow, the next suspects are the audit branch (8 s wait plus paging up to 10,000 records) and the Azure source.

### 5. Build, tests and release
- Frontend: `npm run build` passes (`dist/`, main JS 709 kB / 201 kB gzip, over Vite's 500 kB warning; route-level code splitting would fix it). Tests: `npx vitest run --pool=vmThreads` (21 page tests last passing; **not re-run after the `ScopeOption` type change**). Type check for the build is `tsc -b` (plain `tsc --noEmit -p .` missed the `ScopeOption` error).
- Backend: Core tests 119 passed, 1 skipped (live model eval). API tests could not be built while the user's API was running (it locks the DLLs; only `error CS` lines matter).
- **Deployment zip**: `HexaControl-backend-release.zip` in the project root (Release publish, framework-dependent, no `.exe`/`web.config`, 69 files, `appsettings.Development.json` excluded). Zip entries must use forward slashes (`data/seed/...`): `Compress-Archive` writes backslashes, which break Linux App Service (seed data missing, API 500). Built with a small Python `zipfile` script. Earlier zips in the root: `hexa-api.zip`, `hexa-api-release-2026-12-16.zip`, `hexa-api.previous-2026-12-06.zip`. Deploy via Kudu ZipDeploy as in `AZURE_DEPLOYMENT_GUIDE.md` B3.
- **Settings for a live deployment** (App Service settings): `Connectors__Mode=Live`, `Mvp__AllowLiveConnectors=true`, `Auth__Mode=Entra`, `Cors__Origins__0=<frontend URL>`; `AdvisorLlm__Mode=LlmWithFallback` (and `AdvisorLlm__AgentEnabled=true`) to turn the advisor on. Point `Audit__Path` and `Approvals__Path` at persistent storage (`/home/data/...`) or the audit trail and requests are lost on redeploy.
- Package warning: `Microsoft.Bcl.Cryptography` 10.0.2 has a known high-severity advisory (NU1903). Update before production.

### 6. How to run locally
- Backend: from `backend/`, `dotnet run --project src/HexaControl.Api --launch-profile live` (real data, Entra auth). The default `http` profile is mock data with dev auth. API on port 5023; the Vite dev server proxies to it.
- Frontend: `npm run dev` in `frontend/hexacontrol-web`; `VITE_USE_MOCK` enables the mock layer, `VITE_MOCK_ROLE` defaults to ProductAdmin. Roles: Viewer / Consultant / ProductAdmin.

### 7. Open items
1. Time the live load after the Purview parallelisation; read the new log lines.
2. Add an `X-Dev-User` header in `DevAuthHandler` so two-person approval can be demonstrated in dev.
3. API integration tests for `/changes*` and `/audit/verify` (`ApiTests.cs`).
4. SME-written advisor scenarios for the unmapped plan items (see Plan above); catalogue and guidance remain `draft-pending-SME`.
5. Hosted audit immutability (for example Blob immutability); audit currently is a local hash-chained file.
6. Route-level code splitting in the frontend; update `Microsoft.Bcl.Cryptography`.
7. Items from 2026-12-14 still open: Purview DLP policy configuration, Insider Risk, Communication Compliance, MCAS portal URL decision, refresh the executive briefing .docx.


## Update 2026-12-22 (later): Policy Advisor spec, Phase 0 and Phase 1

Spec: `docs/HexaControl360_Policy_Advisor_Spec.md` (phases 0 to 6, one at a time). Gap analysis: `docs/POLICY_ADVISOR_GAP_NOTE.md`. Decisions D1 to D6 use the spec defaults. The repo now has a git baseline commit (`9f87a13`); nothing from this phase is committed.

### Phase 1 delivered (backend)
- `HexaControl.Core/AdvisorAnswer.cs` (new): the answer contract (`AdvisorAnswer`: request type, status, headline, confidence, evidence, blocks, unknowns, next actions, context, label), `RequestTypes`, `RequestClassifier`, `Tokeniser`, `CsvSafe`, `AnswerBuilder`, `AdvisorFeatureOptions` (`Advisor:UserLevelEvidence`, default false).
- **Request classifier**: deterministic rules on the server, before any model call. Five types. A "how do I / what is" question is always `GENERAL_KNOWLEDGE`; everything else that matches nothing stays `CHANGE_DRAFT`, so existing behaviour is unchanged.
- **Tokeniser**: emails/UPNs, URLs/domains, IPv4/IPv6 and GUIDs become `{user1}`, `{url1}`, `{ip1}`, `{id1}` before text reaches the AI (selection, narration and agent paths, and history). Numbered by first appearance (history first, then message), so no server-side session store is needed. The user's answer has the originals restored. Tests prove, with a fake AI client that records every payload, that no email, name, URL, IP or GUID is sent.
- **Tenant questions** (`TENANT_QUERY`, `INVESTIGATION`, `REPORT`): never reach the AI and never get a library answer. Viewer gets HTTP 403; Consultant/ProductAdmin get an `unsupported` card that says why nothing was read ("switched off" or "not available in this version yet"). The user-level readers themselves are Phases 2 to 4.
- `ChatAsync(req, userId, ct, canSeeUserLevel=false)` is refused-by-default; the endpoint passes the role. `POST /advisor/chat` returns the old fields plus `answer`. Rate limit on `/advisor/chat`: 20 per minute per user (`Advisor:ChatPerMinute`), partitioned by object id.
- `CsvSafe.Cell` neutralises `= + - @`, tab, CR (used by the export endpoints in later phases).
- **Not done in Phase 1**: audit events for investigations/exports (nothing is read yet; do it with Phase 2), `GET /advisor/lookup`, export endpoint, OData filter escaping (no user-supplied filters yet).
- Tests: Core 149 passed, 1 skipped (was 119); API 33 passed (was 30 + 1 environment failure). API test host now pins `AdvisorLlm:Mode=Deterministic` through `UseSetting`; before this, the Development settings plus the developer's user-secrets made one test call the real Azure OpenAI (20 s).

### Phase 1 delivered (frontend, `src/components/advisor/`)
- `AdvisorShell` (3 columns at 1200px and up: 220px task rail, fluid centre, 280px evidence; tablet: rail becomes chips and each answer carries its own "Sources and limits"; phone: one column), `TaskRail` (five tasks plus "Recent", in memory only), `ContextChips` (people covered, rollout style), `Composer`, `AnswerCard` (type and confidence, headline, main block, "What we could not check", at most three actions, collapsed technical details), `EvidencePanel`/`EvidenceList`, `ChangeStepper` (Investigate, Validate, Draft, Preview, Submit; ends at "Waiting for approval. Nothing has changed in your tenant.").
- `pages/Advisor.tsx` rewritten around them: sample-data note, role and live/sample badge, "Try again" on errors, 403 shows the role message with no retry. The old right-hand "Your plan" column is gone: the policy draft now sits inside the answer card. The three tasks that need user-level readers carry a "Next release" tag.
- `api/types.ts` and `api/mock.ts` carry the same answer contract; the mock mirrors the server rules (Viewer 403, tenant questions refused).
- Tests: 26 passed (5 new: answer card, approval journey, tenant refusal, task rail and recent, sample note). Production build passes.
- Not done: the `EntityPicker` (`@` to choose a user or group) comes with Phase 2; no screenshot or real-browser check of the three breakpoints was done (CSS only, plus jsdom tests).

### Housekeeping found
- The git repo tracks `bin/` and `obj/` output, including `obj/.../HotReload/browser-tools-key.private.json`. There is no root `.gitignore`. Add one (build output, `data/*.jsonl`, secrets) and untrack those files before the repo is shared. I did not do this because it rewrites the working tree for git and you did not ask for it.
- Next: Phase 2 (sign-in troubleshooting with the picker, audit events, lookup endpoint). Needs D3 (written approval to run Live) before real reads.


## Update 2026-12-22 (later still): Policy Advisor Phase 2, sign-in troubleshooting

Acceptance test 1 ("Why could {user} not sign in to Teams yesterday?") passes against fake Graph and demo data. **Nothing has been run against the real tenant**: decision D3 (written approval to run Live) is still open, and `Advisor:UserLevelEvidence` is **false by default**, so a deployment behaves as before until it is switched on.

### Backend
- `HexaControl.Core/SignIns.cs` (new): ports `ISignInReader`, `IDirectoryLookup`; `PickedEntity`; `LookupQuery` (type and text validation) and `ODataSafe.Literal` (quote doubling); `TimeRangeParser` (yesterday, today, last N days or hours, last week, this week; uses the browser's IANA time zone, falls back to UTC and says so, refuses more than 30 days); `AppFilter` (Teams, Outlook, SharePoint, OneDrive, Exchange, Azure portal; matched inside the app name, so "Microsoft Teams Web Client" also matches Teams); `SignInErrors` (fixed plain-language text for 14 common error codes plus a generic fallback); `SignInAnalyser` (headline, timeline, metrics, next safe checks, all from templates, no AI); `InvestigationService`.
- Behaviour: no picked person gives a clarification ("Type @ and choose them"); no time range gives a clarification with Today / Yesterday / Last 7 days; confirmed only when a record has an error code; "no events" says so with the retention and interactive-only limits; a refused permission gives `partial` with the permission named and "this is not the same as no sign-in attempts"; follow-ups ("and last week?") reuse the person and the app. The AI is never called for an investigation.
- Names: picked entities are replaced with `{user1}`, `{group1}`, `{device1}` before any AI call (also in history) and restored for the user (`Tokeniser.RegisterEntity`).
- Audit: each investigation writes one event (caller object id, Decision `investigation`, `PackageId` = `investigation:<8-char hash of the user id>`, `rows=N`, outcome). No names, ids, prompts or results. Test proves this.
- `Connectors/Graph/GraphSignIns.cs`: `GraphSignInReader` (GET `/v1.0/auditLogs/signIns` filtered by a validated GUID and two dates, up to 300 records; reads time, app, result, error code, reason, Conditional Access result and device state; **never IP, location or the user's name**; 403 maps to `AuditLog.Read.All` + `Directory.Read.All` and the P1/P2 note) and `GraphDirectoryLookup` (users, groups, devices, max 10, quotes escaped; 403 names `User.Read.All` / `Group.Read.All` / `DeviceManagementManagedDevices.Read.All`). Registered in Live mode only.
- `Infrastructure/DemoIdentity.cs`: invented people and sign-ins (example.com) for Mock mode. Alex Example is blocked from Teams by "Require compliant device" (error 53000); Priya Example has no sign-ins.
- `GET /api/advisor/lookup?type=user|group|device&q=`: Consultant or Product Admin, 403 while the flag is off, 400 on bad input, own rate limit (90 per minute). `POST /api/advisor/chat` accepts `picked`, `timeZone`, `context`, `previousType`.
- Tests: Core 181 passed (1 skipped); API 40 passed.

### Frontend
- `EntityPicker` (type `@`, search people and groups, arrow keys + Enter, Escape, screen-reader status; textarea stays a plain textarea so axe passes), picked chips with remove buttons in `ContextChips`, `Timeline` block and titled `Steps` block in `AnswerCard`, "Investigate a sign-in problem" task (prefills "Why could @"), no longer tagged "Next release". Audit page shows "Advisor investigation".
- The mock mirrors the server (invented people, same answers, follow-ups, 403 for Viewer). **The mock has user-level evidence switched on** so the flow can be demonstrated; the real backend default is off.
- Tests: 30 passed (4 new: picker + investigation, keyboard, ask-who-and-when with follow-up, no sign-ins). Production build passes.

### Not done / to check before real use
1. **Real tenant**: confirm the app registration has `AuditLog.Read.All`, `Directory.Read.All`, `Policy.Read.All`, `User.Read.All`, `Group.Read.All` with admin consent, that the tenant has Entra ID P1 or P2, and that v1.0 `signIns` returns interactive sign-ins only (stated in the limits, still to confirm). Turn on with `Advisor__UserLevelEvidence=true` only after D1 and D3 are approved.
2. The 14 error-code explanations and next checks are written from general knowledge: have an Entra specialist review them (like the catalogue, treat as `draft-pending-SME`).
3. "Yesterday" in the mock uses UTC days; the real server uses the browser's zone.
4. The picker searches people and groups only in the UI; the endpoint also supports devices (used by Phase 4).
5. Next: Phase 3, licence lookup by group or user with CSV export (needs `GroupMember.Read.All` and `Organization.Read.All` confirmed; add the export endpoint and audit it).


## Update 2026-12-22 (Phase 3): licence lookup by group or person, with CSV export

Acceptance test 2 ("Which licences are assigned to Finance?") passes against fake Graph and demo data. As with Phase 2, **nothing has run against the real tenant** and `Advisor:UserLevelEvidence` is still **false by default**.

### Backend
- `HexaControl.Core/Licences.cs` (new): `ILicenceReader` port, `SkuNames` (friendly names for 13 well-known SKU codes; anything else is shown as the raw code), `RequiredLicence` (the "missing required licence" rule comes from the person, never assumed; `E5`, `E3`, `F3`, `P2` and similar are recognised), `AnswerStore` (in-memory copy of a table for 30 minutes, at most 5 per person, only the owner can read it), `LicenceService`.
- Answer: headline ("7 of 8 people in this group have a licence. 2 need a look."), Metrics, "Licences in use" table, "Parts of a licence that are turned off" table, "People (exceptions first)" table (name, sign-in name, account, licences, turned-off parts, note). Exceptions: no licence; disabled account that still holds a licence; and, only when a rule was given, "has a licence but not E5". A "which licences are missing" question without a rule asks which licence (offering the ones in use). Follow-ups ("which of them are missing E5?") keep the group.
- Never calls the AI; names stay on screen and in the export. Audit: one `lookup` event per question and one `export` event per download (rows count, hashed target, outcome; no names).
- `GraphLicenceReader` (`Connectors/Graph/GraphSignIns.cs`): GET `groups/{id}/transitiveMembers/microsoft.graph.user` (users only, nested groups included, capped at 5000) or `users/{id}`, plus `subscribedSkus`. 403 on members names `GroupMember.Read.All` + `User.Read.All`; 403 on SKUs names `Organization.Read.All` and the answer still shows counts with short ids. Demo data: "Finance Example" (8 people) in Mock mode.
- Endpoints: `GET /api/advisor/answers/{id}/rows?offset=` (next 50 rows) and `GET /api/advisor/answers/{id}/export?format=csv` (UTF-8 with BOM for Excel, `Cache-Control: no-store`, formulas neutralised, no file stored on the server). Consultant or Product Admin only, 404 for anyone but the owner, 404 when the flag is off, 400 for other formats. CORS now exposes `Content-Disposition`.
- `DevAuthHandler`: optional `X-Dev-User` header gives a second dev person (development only), which also covers the earlier open item for two-person approval demos.
- Classifier: "who in X is missing E5?" style questions are tenant questions.
- Tests: Core 196 passed (1 skipped), API 44 passed.

### Frontend
- `DataTable` (real `<table>`, scoped headers, caption "Showing 8 of 8", stacked rows on a phone, "Show next 50"), "Download CSV" button (with expired and role messages), `api.download`, audit labels for `lookup` and `export`, "Look up licences" task (prefills "Which licences are assigned to @"). The mock mirrors the server (Finance Example with 8 people, Large Example with 120).
- Tests: 33 passed (3 new). Production build passes.

### Not done / to check before real use
1. Real tenant: confirm `GroupMember.Read.All`, `User.Read.All` and `Organization.Read.All` are consented, and that transitive members of a large group page correctly. Group-based licensing shows as the person's licence (the answer says so).
2. The friendly SKU names and the E5/E3 family matching are from general knowledge: have a licensing specialist review `SkuNames`.
3. The CSV is held in server memory only; with more than one server instance, a download or "next 50" may hit a different instance and say "expired". Move `AnswerStore` to a shared cache before scaling out.
4. Next: Phase 4, Intune Windows compliance report with CSV (reuse `AnswerStore`, `DataTable` and the export endpoints; `DeviceManagementManagedDevices.Read.All`).

## 2026-12-22 — Policy Advisor Phase 4: Intune Windows compliance report

- New `Core/Devices.cs` (`DeviceService`, `IDeviceReader`), `GraphDeviceReader` (GET `/v1.0/deviceManagement/managedDevices`, fixed filter `operatingSystem eq 'Windows'`, cap 5000; group scope = devices whose primary user is a transitive member, cap 20000 members) and `DemoDeviceReader` (12 invented devices; Finance Example sees 5).
- Report: totals (Devices / Compliant / Not compliant / Other or unknown / No sync 30+ days) are checked to add up; unusual states are listed as Intune reports them, never merged. Never-synced devices count as stale. Rows paged by 50; CSV via the existing export endpoint, filename `windows-compliance-YYYYMMDD.csv`. Filters (non-compliant / stale / all) re-run the report and the CSV matches what is on screen.
- Same rules as before: Consultant/ProductAdmin only, flag `Advisor:UserLevelEvidence`, AI never called, audit holds only a hash and a row count.
- Permission to grant on the app registration for a live check (D3, needs written approval first): `DeviceManagementManagedDevices.Read.All` (+ `GroupMember.Read.All` for group scope).
- Frontend: devices mock, "Get a report" task enabled, `AnswerContext.topic/filter`.
- Tests: Core 210 pass (+13), API 45 (one approval test is intermittently flaky: `Approval_decision_requires_Consultant(ProductAdmin)` returned 500 on 2 of 6 runs, not yet diagnosed), frontend 35, build OK.

## 2026-12-22 — Policy Advisor Phase 5: "Block example.com" (URL / domain block draft)

- New catalogue scenario **PA-11 "Block a website"** (`draft-pending-SME`, `parameter: "domain"`) with controls DEF-NET-01..03 (custom network indicator audit/warn/block, network protection + SmartScreen, onboarding + "Custom network indicators" on). Wording is mine, not SME-reviewed: it needs SME review before it is trusted (also the portal menu names in the checks table).
- `Core/UrlBlock.cs`: `DomainName` (strict host-name parser: no IPs, ports-only-valid, no user info, no path kept; protected core Microsoft domains such as microsoftonline.com / sharepoint.com are refused) and the guided flow `UrlBlock.Run`. Order of questions: devices (scope), then goal (open vs upload), then strictness (mode). An upload goal is sent to the Purview scenario (PA-01) instead of drafting a block. The AI is never called, nothing is read from the tenant, the dropdown scope/mode are ignored on purpose (the spec says to ask).
- The answer is the normal change draft plus a "Before anyone applies this: checks" table (licence, antivirus, network protection, SmartScreen, custom network indicators, onboarding, existing indicator). All seven are **Unknown** with the portal step to check by hand; nothing is claimed as checked. Limits shown: domain level outside Edge, delay in reaching devices, unmanaged devices not covered.
- The domain travels as `AdvisorRequest.Target` / `SubmitChangeRequest.Target`, is re-validated server-side everywhere (draft, impact, submit), is part of `ChangePackage` (so part of the hash), and the rollback text is "delete the custom network indicator for X". The flow state rides in `AnswerContext` (Domain, Goal, ScopeId, ModeId), re-validated each turn; tampered values are dropped.
- Parametrised scenarios are hidden from the model (LLM select, agent tools) and from keyword matching, so only this flow can produce them. They still appear as a starter chip.
- Frontend: mock mirrors the flow, `AdvisorOutput` now sends the scope/mode/target shown on screen, types extended.
- No indicator is created and no tenant write exists. Live-tenant checks of these prerequisites (reading licences/indicators) are not built.
- Tests: Core 244 pass (+34), API 46, frontend 37, build OK. Golden set gained IN-23.

## 2026-12-22 — Policy Advisor Phase 6: readiness question, evaluation set, docs

- "Is my tenant ready to enforce this?" (`Core/ReadinessAnswer.cs`): uses the plan in context (`AnswerContext.Scenario`, now set on every plan answer) or a plan named in the question; otherwise asks which. Each prerequisite is matched to a Readiness-page row only when the row's capability name appears in it; everything else is Unknown. Before validation nothing may be called Ready. Draft plans get no percentage. Deterministic, open to every role, AI never called.
- Classifier fixes found by the eval set: "Sign-in failed ..." and "How does ... work?" were mis-typed.
- `ReadinessAndEvalTests`: at least 4 cases per request type plus ambiguous/off-topic/hostile input. Docs: `docs/POLICY_ADVISOR_GUIDE.md`.
- Tests: Core 277 pass, API 46, frontend 39, build OK. Live-model eval still opt-in. This completes spec phases 0 to 6.

## 2026-12-22 — Housekeeping after Phase 6

- Deployment zip rebuilt: `HexaControl-backend-release.zip` (Release publish with all Advisor work incl. PA-11, forward-slash paths, no `appsettings.Development.json`, 69 files).
- Intermittent API test failure (a POST returning 500) diagnosed and fixed: `Audit:Path` is read when services are registered, before the test host's in-memory config applies, so parallel test hosts shared one `data/audit.jsonl` and raced on the file. Test host now sets it with `UseSetting` per host. 25 of 25 consecutive runs pass (was about 1 in 3 failing). Production code unchanged. Note for deployments: if two app instances ever share one audit file path they will race the same way, so give each its own path or immutable storage.

## 2026-12-22 — ENG-002 Phase 1: sign-in investigation (access control, audit, lookup, search, timeline, event evidence)

Spec: `docs/HexaControl360_ENG002_Signin_Spec.md`. Gap report: `docs/ENG002_GAP_REPORT.md`. Feature flag `Investigations:SignIn:Enabled` is **false by default**. Fake Graph only: nothing has been read from a tenant (decision D6 still needs written approval before any probe).

### Built, in this order
1. **Audit base**: `AuditEvent` gained optional `SubjectObjectId, TenantId, CaseId, Window, Action, ResultCount`. They join the SHA-256 chain only when present, so old events keep their hash (tested). `InvestigationAudit` writes `lookup / search / view / denied` (`analyze` and `export` are reserved for Phase 2). No UPN, IP, search text, payload or token.
2. **Access control**: `InvestigationAccess` (flag, then role `Consultant`/`ProductAdmin`, then tenant `tid` claim; role and tenant refusals are audited as `denied`), `SubjectScope` (`AllowedGroupIds`, empty means nobody unless `AllUsers=true`; unknown and out-of-scope people get the same 403; membership via GET `users/{id}/transitiveMemberOf`, fail closed), `CaseStore` (memory only, 60 min, owner-bound, a foreign case is the same 404 as a missing one).
3. **Lookup, search, event view**: `SignInCaseService`; routes in `Api/SignInEndpoints.cs` under `/api/investigations/signin` (`GET /status`, `POST /users/lookup`, `POST /search`, `GET /events/{id}?caseId=`, `GET /audit` for ProductAdmin). Identifiers in POST bodies. Per-user rate limit policy `investigation`.
4. **Graph source** (`Connectors/Graph/GraphSignInSource.cs`): GET only, `ReadOnlyGuardHandler` unchanged. Validated GUIDs and dates only in OData; app and correlation filters run in code. Paging, cap 200, `ReportingLimiter` (5 per 10 s, shared), 429 retried with `Retry-After` twice then returned as a partial result with the reason. `GraphReadException` now carries Graph's short error `code` and `RetryAfter` (never the message or payload) so permission and licence failures are different states. States never merged: ok, no-events, no-permission, no-licence, outside-retention, throttled, connector-off, error.
5. **Fixtures**: `Infrastructure/FakeSignInSource.cs` (invented people at example.com, also used in Mock mode) and Graph-shaped JSON in `tests/HexaControl.Core.Tests/Fixtures/`.
6. **Frontend**: `/investigate/signin` (`pages/InvestigateSignIn.tsx`, `components/signin/*`), mock in `api/mockSignIn.ts`, link in the Advisor task rail (only when the server says enabled and role allowed), Approval page label for the new audit events. Stacked under 900 px with "What we know" first once a sign-in is picked.
7. `DevAuthHandler`: optional `X-Dev-Tenant` header adds a `tid` claim (development only). `/api/audit` hides these events from everyone but ProductAdmin.

### Not in Phase 1 (by plan)
Question bar and chat entry, playbooks and diagnosis (the screen says "Diagnosis: not available in this release"), export, current CA policy configuration ("as it is now"), audit rotation and 90-day trimming, `analyze` and `export` audit actions, Intune device correlation, change draft. The old chat sign-in path (`InvestigationService`, `Advisor:UserLevelEvidence`) is untouched and still has its own tests.

### Assumptions to confirm in the probe
`requestId` is the sign-in `id`; the licence error code contains `NonPremium`; `appliedConditionalAccessPolicies` is omitted (not empty) when the policy permission is missing; whether `Directory.Read.All` is needed for `signIns`; Teams app display names for `AppAliases`; the membership GET works with the app's permissions; user lookup matches display name as well as sign-in name (a superset of the spec).

### Tests
Core 332 pass (+55, 1 skipped), API 57 pass (+11, 6 consecutive runs), frontend 49 pass (+10), `tsc -b` clean, build OK. The API tests must be built to a separate folder while the dev API process holds its DLLs (`dotnet test ... --artifacts-path <scratch>`).

## 2026-12-23 — ENG-002 Phase 2: playbooks, diagnosis, chat entry, export, audit completion

Still flag-off by default and fake Graph only. No live probe has been run. Not committed.

### Built
1. **Playbooks**: `backend/data/seed/signin-playbooks.json` (14 categories, 19 code entries from the spec table, a fallback). Meaning and first check are copied from the spec table. Every entry is `draft-pending-SME`; 500121 is `smeToConfirm`. `SignInPlaybookLoader` refuses a duplicate code, an unknown category or any link that is not a static https `*.microsoft.com` link.
2. **Diagnosis** (`Core/InvestigationDiagnosis.cs`, deterministic, no AI): CONFIRMED needs the code in the table plus Microsoft's reason; LIKELY needs two listed pieces of evidence; UNKNOWN says what is missing. A CA policy is named only from an applied entry with result `failure`; report-only results are listed apart and never explain a block; a prompt for more proof (50076 and similar) is never read as a failed MFA; a later success to the same app is stated; at most 3 checks; no events never means "no issue"; each failure state has its own answer. `POST /analyze` stores the result on the case and audits `analyze`.
3. **Chat entry**: when ENG-002 is on, a sign-in question in the chat returns an answer with an "Open the sign-in investigation screen" action (`open-signin`). The AI is not called and nothing is read. The question travels in router state, not the URL. The classifier now also treats "why was/is/did ... blocked/denied/locked out" as an investigation (the spec's own example did not match before). `POST /interpret` reads person, date, time and app by rules; the person confirms before searching.
4. **Export**: `POST /{caseId}/export` gives JSON, CSV or a print view, built on demand and never stored. IP and location are left out unless ticked. CSV cells starting `= + - @` tab or CR are neutralised; the print view is HTML-encoded and links only to static microsoft.com pages. Headers: `no-store`, a CSP, `nosniff`. Audited as `export` (format, plus `+location`).
5. **Audit store**: monthly rotation (`audit-yyyy-MM.jsonl`), the hash chain carries across files, verification spans files. `Audit:RetentionDays` (default 0 = keep everything); above 0, rotated files older than that are deleted and verification starts at the oldest remaining event's own PrevHash.
6. **Frontend**: question bar ("Read it"), "Analyse this sign-in" and "Analyse all", a "What happened?" panel (word and icon badge, `aria-live`, up to 3 checks with links and a "you will know it worked when" line), export buttons with an "Include IP address and location" box (off), `DiagnosisPanel`, `downloadPost` in the client, and the mock layer mirrors the rules.

### Decisions for you
- **`Audit:RetentionDays` is one shared store.** Setting it to 90 would also trim approval audit history, not only sign-in events. It stays 0 until you decide.
- Playbook portal paths, links, the draft wording and the 500121 meaning need a Microsoft identity specialist.
- Current CA policy configuration ("as it is now") is not built.
- The old chat sign-in path still runs when ENG-002 is off.
- The live tenant probe still needs your written approval. Phase 3 (follow-ups, Intune correlation, change draft) is not started.

### Tests
Core 382 pass (+50, 1 skipped), API 63 pass (+6, 3 consecutive runs), frontend 59 pass (+10), `tsc -b` clean, `npm run build` OK (same chunk-size warning).

## 2026-12-23 — ENG-002 Phase 3: follow-ups, Intune device correlation, change draft

Scope chosen by you: all three, minimal; change draft is a free-text recommendation (no catalogue scenario). Deterministic, no AI, no tenant writes, fake sources only. Flag off by default. Not committed.

### Built
1. **Follow-ups** (`POST /{caseId}/followup`): four fixed questions (what happened next, did the same error repeat, were other apps affected, which policies were involved). No free text. Answers come only from the case already loaded; nothing new is read. Each states its limits (a filtered search did not read other apps; empty proves nothing). Audited `followup`.
2. **Device correlation** (`GET /events/{id}/device?caseId=`): looks the Entra device id up in Intune by `azureADDeviceId` (spec R2). New switch `Investigations:SignIn:DeviceCorrelation`, **off by default** because it needs `DeviceManagementManagedDevices.Read.All`. States stay apart: ok, not-found, no-device, ambiguous, no-permission, throttled, connector-off, error. Anything but a known compliant/noncompliant word gives UNKNOWN; an unrecognised compliance word is shown as written. The result is labelled "state now". Reads only compliance, OS, version and last sync. Audited `device`. Spec test 8: the rest of the case works when Intune is off or refused.
3. **Change draft** (`POST /{caseId}/change-draft`): needs a diagnosis first. Builds a server-side package (`signin-recommendation`, "Recommendation only", marked draft-pending-SME) that names no person, then with `submit=true` goes through the existing `/changes` workflow via the new `ChangeRequestService.SubmitServerPackage` (the shared `Enqueue` now backs both paths). Pending, hashed, audited, separation of duties unchanged, `productionChange` always false. Audited `change-draft` (draft, then "submitted CR-xxxx").
4. **Frontend**: "Check the device", follow-up buttons, "Create change draft" then "Submit for approval" (preview first), link to `/approval`. Mock mirrors all three.

### Decisions and open items
- Device lookup needs your approval for the extra Graph permission before the flag is turned on anywhere real. `GraphDeviceEvidenceSource` has never run against a tenant.
- The change draft's wording and the 'signin-recommendation' type need a quick look from whoever approves changes. Approvers see policy names and error codes, never the person.
- Not built: current Conditional Access configuration ("as it is now"), beta non-interactive sign-ins (D4), delegated access (D1).

### Tests
Core 397 pass (+15, 1 skipped), API 66 pass (+3, 3 consecutive runs), frontend 64 pass (+5), `tsc -b` clean, build OK.

## 2026-12-23 — Executive overview redesign (frontend only)

Spec: `docs/HexaControl360_Executive_Redesign_Spec.md`; target `docs/design/executive-target.png`. No file under `backend/` was touched (compared with a snapshot taken before the work). Not committed.

- `pages/Executive.tsx` rewritten; `pages/executiveModel.ts` (pure counting/sorting), `content/riskPresentation.ts` (titles, default owners, score captions, Ask routing; wording and owners are drafts for the Product Owner).
- Rules: a workload is assessed if it has a Healthy/Attention/Critical finding; Critical = status Critical, "High" = status Attention; Sample/Info/Unavailable never count. Purview never shows a score (hard-coded by name: the API cannot say its score is null and still returns the seeded value). Ask goes to `/advisor` (router state, autorun) or `/plan` for "what to fix first" questions.
- `WorkloadDrawer` got two optional props (`scoreNote`, `focus`); behaviour is unchanged without them. Old verdict/gauge/kpi/road CSS removed; `.sev` kept (Advisor uses it).
- Mock mode (`api/mock.ts`): Entra, Defender, Intune are "assessed" with one critical and two attention findings, Purview/Azure stay Sample, so the page reproduces the design. This also changes the Posture page and drawer in mock mode (the drawer banner then says "Real data" for those three).
- Tests: `pages/executive.test.tsx` (12). Frontend 75 pass with `npx vitest run --pool=vmThreads` (the default pool fails to start the suite here), `tsc -b` clean, build OK.
- Open: "High" counts every Attention finding (e.g. Secure Score under 100% is always Attention); Azure score can be seeded when it has no assessments; live view not checked against a tenant.

### 2026-12-23 (later): left sidebar menu

- `app/Layout.tsx` + `Layout.module.css` rewritten: from 1100 px the menu is a 220 px left sidebar (icons + labels, collapse button, choice kept in `localStorage` key `hc360.nav.collapsed`); below 1100 px it is the old row of tabs. The Policy Advisor gets the 68 px icon strip between 1100 and 1499 px so its own side panels keep their width. Print gets the full width back. This is shared by every page.
- Checked in mock mode at 1280 px: Posture, Readiness, Improvement Plan, Approval, Onboarding, sign-in investigation (no horizontal overflow). `app/layout.test.tsx` added. Frontend 77 tests pass with `--pool=vmThreads`.
- Open: on very wide screens the page is centered beside the sidebar (left-align is a one-line CSS change); `/report` print output not visually checked; not checked against the live tenant.
- 2026-12-23: the Executive page no longer has the 1500 px width cap or centering (spec section 6 said 1500 px). It fills the space beside the sidebar and starts at the same left edge as the other pages, which looked wrong on wide screens when centered. To bring the cap back, add `max-width:1500px` to `.xo` in `styles/app.css`.
- 2026-12-23: each Executive coverage card now carries a small plain-language line: what the percentage measures (`SCORE_BASIS` in `content/riskPresentation.ts`) plus "From your data: ..." (the `currentState` of entra-1, defender-2, intune-1 or azure-2; never from Sample or Unavailable findings). Purview says it has no score and why; unassessed cards say no live data yet. Mock evidence lines do not reconcile with the mock scores (the live ones come from the same collector as the score).
- 2026-12-23: Executive page made compact (smaller type and spacing, wider risk columns) so it needs less scrolling on laptops: about 918 px tall at 1366 px wide, 901 px at 1536 px. All `.xo-*` rules are in the last block of `styles/app.css`.
- 2026-12-23: Policy Advisor dropdowns checked. "Which people does this cover?" comes from `GET /scenarios` (catalogue.json seed, then `DemoService.AdvisorAsync` overlays live counts). Only "All enabled members" is live by default; "Finance users" and "Pilot group" stay seed numbers (126 and 25, plus a 113/13 device split for Finance) until `Graph:ScopeGroups:finance` / `:pilot` name real Entra groups (App Service: `Graph__ScopeGroups__finance`, `Graph__ScopeGroups__pilot`; needs group read consent; device split only for groups of 300 users or fewer; refresh within `Graph:CacheSeconds`). "Rollout style" is the fixed catalogue.json `modes` list (an SME-owned product choice, not tenant data). Frontend change: `plainLabel` now shows "(example numbers)" for a seed group instead of hiding the marker. Product Owner still has to supply the two group names.
- 2026-12-23: live mode must not show example data as real (frontend only, `content/exampleData.ts`). A workload whose facts contain the server's "Sample data: no live data..." line is an example: Posture cards show "Not connected" with no score or improvement count, the drawer says so, and the Report scorecard shows "Example data". Purview never shows a score (the API still sends the seeded 54). "Prioritized gaps" and the Report overall score leave example areas out (the server's totals still include their seeded counts, which is a backend fact). Advisor group dropdown in a live tenant lists only groups marked "(live)"; if none are, all are marked "(example numbers)". Remaining example content in live mode, all labelled: the demo approval package on the Approval page, and any workload without a connector. Finance and Pilot become live only when `Graph__ScopeGroups__finance` / `__pilot` are set.
- 2026-12-23: Policy Advisor first open fixed. The conversation panel (`.ad-thread`) used to scroll itself to the bottom on load (the `endRef` effect) and had its own inner scroll, which hid "Needs your attention" and the top of the starters. Now it only follows the conversation once there is a message or a pending reply, and the empty state has no inner scroll (`.ad-thread.empty`), so the page opens at the top and scrolls as a whole. Test in `pages/livedata.test.tsx`.
