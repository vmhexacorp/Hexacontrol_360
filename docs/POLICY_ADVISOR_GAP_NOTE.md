# Policy Advisor: Phase 0 gap note (2026-12-22)

Compared `docs/HexaControl360_Policy_Advisor_Spec.md` with the code. Where they differ, the code is what exists today.

## 1. What already matches the spec (keep, extend)

| Spec item | In code |
|---|---|
| Read-only rule | `ReadOnlyGuardHandler` allows GET plus three reviewed POSTs. Sign-in, licence and device reads are all GET, so no change is needed. |
| Engine, catalogue, guidance | `AdvisorEngine`, `catalogue.json` (10 scenarios, 25 controls), `guidance.json` (https `*.microsoft.com` only). |
| No invented numbers | `NarrativeGuard` in `AdvisorChat.cs`. |
| Agent tools | `AdvisorAgent.cs`: read-only, allow-listed, aggregate facts only, no free-form identifiers. |
| Approval flow | `ChangeRequests.cs`, hash, separation of duties, hash-chained audit, `/changes*`. |
| Roles | `Viewer`, `Consultant`, `ProductAdmin` policies in `Program.cs`. |
| Hashed user id in logs | `AdvisorChatService` logs `Hash(userId)` only. |

## 2. Gaps (what the spec needs that does not exist)

| # | Gap | Spec ref | Size |
|---|---|---|---|
| G1 | **No request-type classifier.** Chat intents are only `recommend / clarify / answer / out_of_scope`. The five types (`GENERAL_KNOWLEDGE`, `TENANT_QUERY`, `INVESTIGATION`, `REPORT`, `CHANGE_DRAFT`) do not exist. | 4 | Medium |
| G2 | **No `AdvisorAnswer` contract.** `POST /advisor/chat` returns `ChatResponse` (source, intent, message, result, clarifyingQuestion, notice, version). No evidence, confidence, blocks, unknowns, nextActions or context. | 6 | Medium |
| G3 | **No tokeniser.** The user's message and history go to the model unmodified, so an email, UPN, URL, IP or GUID typed in chat would reach the AI. Highest-priority safety gap. | 5.2-5.4 | Medium |
| G4 | **No user-level connectors.** Everything is aggregate. There is no reader for sign-ins, group members with licences, or Windows device rows. The group-member and device reads inside `GraphPostureSource` only count. | 7.1-7.3 | Large |
| G5 | **No entity picker or lookup endpoint** (`/advisor/lookup`). | 5.3, 6 | Medium |
| G6 | **No export endpoint** and no CSV neutralising (`= + - @`, tab, CR). | 5.8, 6 | Small |
| G7 | **Roles are not checked per endpoint for user-level data**, and there is no rate limit. `/advisor/chat` needs only Viewer. `Advisor:UserLevelEvidence` flag does not exist. | 5.10, D1 | Small |
| G8 | **Audit has no investigation or export events** (caller oid, request type, hashed target, row count, outcome). | 5.9 | Small |
| G9 | **OData filter escaping and time-range/domain validation helpers** do not exist (no `$filter` on user input yet). | 5.7 | Small |
| G10 | **No URL/domain block scenario** in the catalogue. | 7.4 | Medium (needs SME wording) |
| G11 | **Screen is the old single-column chat plus form.** No task rail, evidence panel, context chips, `@` picker, answer card order, change stepper, or the full set of states. Components in the spec's list do not exist. | 8 | Large |
| G12 | **Evaluation set** has 52 cases but is not organised per request type (spec: at least 4 per type, including ambiguous and off-topic). | 10.12 | Small |
| G13 | **No git repo and no `.gitignore`.** Spec asks for `git init` and a baseline commit first. I have not done this: nothing has been committed and you have not asked for it. | 0 | Small |

## 3. Permissions (section 7): status

I cannot probe the real tenant (decision D3: no written approval to run Live on the real tenant). So "documented" below means the permission is listed in `backend/docs/GRAPH_PERMISSIONS.md`. It does not mean it is consented. Each one must be checked in the tenant.

| Flow | Permission | Status |
|---|---|---|
| Sign-ins | `AuditLog.Read.All` | Documented. Also needs Entra ID P1 or P2. |
| Sign-ins | `Directory.Read.All` | Documented as optional lookup permission. |
| Sign-ins (CA result) | `Policy.Read.All` | Documented and already used for CA policies. |
| Licences | `User.Read.All` | Documented and used. |
| Licences | `GroupMember.Read.All` | **Not in the required list.** Code reads `transitiveMembers`, so confirm it works. |
| Licences | `Organization.Read.All` (SKU names) | Documented as **optional**. Make it required for this flow. |
| Windows compliance | `DeviceManagementManagedDevices.Read.All` | Documented and used. |
| URL block prerequisites | Defender for Endpoint licence, indicators, network protection state | **Not read today.** Mark `unknown` with a manual portal step (spec 7.4). |

## 4. Decisions and defaults used

D1 to D6 take the spec's defaults: user-level evidence off behind `Advisor:UserLevelEvidence=false`; app-only access; fake Graph only until D3 is approved; curated library only; no log upload; export for Consultant and ProductAdmin, every export audited.

## 5. Plan for Phase 1 (next)

Phase 1 delivers: answer contract, new layout, tokeniser, role checks, and moving knowledge and change answers onto the new card.

1. **Backend**: `AdvisorAnswer` types; request-type classifier (deterministic rules first, model only as a tie-breaker, and only on tokenised text); `Tokeniser` (emails, UPNs, URLs, IPs, GUIDs to `{user1}`, `{url1}`, with a per-session map in memory); `UserLevelEvidence` option; rate limit on `/advisor/chat`; audit event shape. `ChatResponse` stays until the UI moves.
2. **Tests**: tokeniser tests with a fake AI client that records every payload and proves no identifier reaches it (acceptance test 5); existing tests keep passing.
3. **Frontend**: `AdvisorShell`, `TaskRail`, `Composer`, `ContextChips`, `AnswerCard`, `EvidencePanel`, and the `PolicySteps` / `ChangeStepper` blocks, moved from `AdvisorOutput`. Responsive at 1200 / 768 / 320 px, with `aria-live`, and the empty, loading, clarification, error and sample-data states.
4. Report and stop. Phases 2 to 6 follow one at a time.

## 6. Status after Phase 1 (2026-12-22)

Closed: G1 (classifier), G2 (answer contract), G3 (tokeniser), G6 (CSV neutralising helper), G7 (role check and rate limit), G11 (screen shell, answer card, evidence, stepper).
Still open: G4 (user-level readers, Phases 2 to 4), G5 (picker and lookup, Phase 2), G8 (audit events, Phase 2), G9 (OData escaping, Phase 2), G10 (URL block scenario, Phase 5), G12 (evaluation set by request type, Phase 6), G13 (git: baseline exists; no root .gitignore, build output is tracked).

## 7. Status after Phase 2 (2026-12-22)

Closed: G5 (picker and lookup), G8 (investigation audit events), G9 (OData escaping and range validation) and the sign-in part of G4.
Still open: G4 for licences (Phase 3) and Windows devices (Phase 4), export endpoint (Phase 3), G10, G12, G13. Real-tenant checks listed in HANDOFF.md.

## 8. Status after Phase 3 (2026-12-22)

Closed: G6 (export endpoint with audited downloads) and the licence part of G4. Table paging and the CSV store are reusable for Phase 4.
Still open: Windows device report (Phase 4), G10 (URL block scenario, Phase 5), G12 (evaluation set by request type, Phase 6), G13 (git hygiene). Real-tenant checks are listed in HANDOFF.md.

## 9. Status after Phase 4 (2026-12-22)

Closed: the Windows device report (acceptance test 3), with CSV export and filters. Open: G10 (URL block scenario, Phase 5), G12 (evaluation set, Phase 6), G13 (git hygiene: bin/obj tracked, no .gitignore). New: intermittent 500 in `Approval_decision_requires_Consultant(ProductAdmin)` to diagnose. Live-tenant run still waits for written approval (D3).

## 10. Status after Phase 5 (2026-12-22)

Closed: G10 (URL / domain block draft with approval). Open: SME review of PA-11 wording and portal steps; reading the prerequisites from the tenant (all show Unknown); G12 (evaluation set by request type, Phase 6); G13 (git hygiene); the intermittent approval test failure noted in section 9.

## 11. Status after Phase 6 (2026-12-22)

Closed: readiness question, G12 (evaluation set by request type), docs (`POLICY_ADVISOR_GUIDE.md`). Still open: SME review of PA-02..PA-11 wording; reading Block prerequisites from the tenant; G13 (git hygiene); real-tenant checks (D3); intermittent approval API test; shared cache for exports; rebuilding the deployment zip.

## 12. Update (2026-12-22)

The intermittent approval API test failure (sections 9 and 10) is fixed: it was test hosts sharing one audit file, not a product bug. Deployment zip rebuilt with the Advisor work. Still open: SME review of PA-02..PA-11, tenant reads for Block prerequisites, G13 git hygiene, real-tenant checks (D3).
