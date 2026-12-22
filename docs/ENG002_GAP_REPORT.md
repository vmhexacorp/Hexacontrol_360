# ENG-002 sign-in troubleshooting: Phase 0 gap report (2026-12-22)

Scope of this report: Phase 0 only. No feature code was written, no live Graph call was made, and no sign-in or user data was read. Everything below comes from reading the code, `HANDOFF.md`, the `hexacontrol-mvp-spec` skill and `docs/HexaControl360_ENG002_Signin_Spec.md` (called "the spec" here).

Status labels: **Verified** = read in the code this session. **Unverified** = needs the permission and licence probe on a test tenant (needs your written approval, decision D6). Nothing in the "Graph behaviour" rows is verified against a real tenant.

## 1. Housekeeping

| Item | Finding |
|---|---|
| File names | The spec is `docs/HexaControl360_ENG002_Signin_Spec.md` (not `docs/ENG002_SIGNIN_SPEC.md`). `docs/POLICY_ADVISOR_SPEC.md` does not exist; the file is `docs/HexaControl360_Policy_Advisor_Spec.md`. |
| Git baseline | A repo already exists (`9f87a13`, `0f6828a`, `0687622`). No baseline commit was needed or made. The only untracked file is the spec itself; I did not commit it or this report. |
| Secrets and build output | `.gitignore` already excludes bin/obj, `*.zip`, `audit*.jsonl`, `.env`, `*.private.json`. `git ls-files` shows no `.jsonl`, `.env` or `*.private.json`. A text search of tracked non-doc files found no secret value. `appsettings.json` does hold the tenant ID and app client ID (identifiers, not secrets). `appsettings.Development.json` is tracked and holds only dev switches. |
| Known history item | The first commit still contains an old hot-reload tooling key file (reported earlier). Not related to ENG-002. |
| Test baseline | Last run before this task: Core 277 pass / 1 skipped, API 46 pass, frontend 39 pass, build OK. Not re-run in Phase 0 because no code changed. |

## 2. What already exists, and what to reuse

Policy Advisor Phase 2 already built a smaller sign-in investigation. ENG-002 extends it. It is not a green field.

| Area | What exists (verified) | Use for ENG-002 |
|---|---|---|
| Roles | Three roles. Policies `Viewer`, `Consultant` (Consultant + ProductAdmin), `ProductAdmin` in `Program.cs`. `DevAuthHandler` gives a role via `X-Dev-Role` and a second person via `X-Dev-User`. | Reuse as is (R5). Investigator = `Consultant`, Approver = `ProductAdmin`. |
| Graph reader | `GraphReader` / `RestReader`: GET only, paging, retries 429 up to 4 times (honours `Retry-After`, waits up to 30 s each), retries 5xx. Errors carry status only. | Reuse. Needs extensions, see 3.7 and 3.8. |
| Read-only guard | `ReadOnlyGuardHandler` allows GET plus three reviewed POST paths. Every Graph call in the spec is a GET. | **Unchanged**, as the spec requires. |
| Sign-in reader | `ISignInReader` / `GraphSignInReader` (`Connectors/Graph/GraphSignIns.cs`): GET `/v1.0/auditLogs/signIns`, filter on a validated GUID and two dates, `ODataSafe.Literal`, 403 mapped to a missing permission. | Extend. |
| Time and app parsing | `TimeRangeParser`, `AppFilter`, `LookupQuery`, `ODataSafe` in `Core/SignIns.cs`. | Reuse `ODataSafe` and `LookupQuery`. `AppFilter` must become configurable (3.6). |
| Diagnosis text | `SignInErrors` (14 codes), `SignInAnalyser`, `InvestigationService` (deterministic, no AI). | Replace with the playbook file and a new analyser (3.3). Keep until the new path is wired, then retire. |
| Audit | `IAuditStore` + `JsonLinesAuditStore` (append-only, SHA-256 hash chain, `Verify()`). `InvestigationService` already writes one event per question (hashed target, row count, outcome; no names). | Reuse the store and chain. Needs new fields and rotation (3.4). |
| Change workflow | `ChangeRequestService`: server-built `ChangePackage`, SHA-256 hash re-checked at decision, separation of duties, `ProductionChange` always false, audit on every action. | Sprint 3 only. Reuse the pattern. Not needed in Phase 1 or 2. |
| Case memory | `AnswerStore`: in-memory, 30 min, 5 per user, owner-only, 404 for others. | Copy the pattern into a new `CaseStore` (60 min). Do not reuse the class: it stores tables, not cases. |
| Rate limiting | Per-user fixed-window policies `advisor-chat` (20/min) and `advisor-lookup` (90/min). | Add a new policy `investigation` and one shared limiter for the reporting API (3.7). |
| AI isolation | Investigation never calls the AI. A tokeniser and `SafetyTests` exist. | Keep. Add test 13 for the new routes. |
| Chat entry | `RequestClassifier` already detects sign-in questions; `AdvisorChat` runs them inline when `Advisor:UserLevelEvidence` is on. | Phase 2 decision, see 4 (Q4). |
| Frontend | `app/router.tsx`, `app/routes.ts`, `auth/roles.ts` (reads roles from the ID token), `EntityPicker`, `Timeline` block, `api/mock.ts` with demo sign-ins, tokens in `app.css`, axe tests in `pages.test.tsx`. | New page `/investigate/signin`. Reuse tokens, role helper, mock pattern. |
| Test tooling | `HexaFactory` test host pins per-host audit path. Fake readers: `DemoSignInReader`, `DemoDirectory` (invented people at example.com). | Add a richer fake Graph with fixtures for the 13 tests. |

## 3. Conflicts and gaps against the spec

### 3.1 Two sign-in features would exist side by side
The chat path (`Advisor:UserLevelEvidence`, inline answer, 30-day window, 300 events, picker by `@`) and the spec's screen (`Investigations:SignIn:Enabled`, case, 7-day window, 200 events, user lookup by UPN) overlap. Two diagnosis engines would drift. See question Q4.

### 3.2 Event data is too thin for the spec
`SignInEvent` has no id, correlation id, request id, IP, location, device id or name, session controls, or report-only separation, and `GraphSignInReader` deliberately drops IP and location. A test (`Graph_sign_in_reader_reads_with_GET_filters_by_user_and_time_and_drops_ip_location_and_name`) enforces that, so **Phase 1 must change this test on purpose**. IP and location may only be returned to `Consultant` and `ProductAdmin` and excluded from export by default (D3), so they need a role-aware projection, not an always-on field.

### 3.3 Existing diagnosis conflicts with the spec rules
| Existing behaviour | Spec rule | Effect |
|---|---|---|
| Any non-zero code counts as "failed". | R6: "Interrupted" is derived from the error-code table. Test 3: an MFA interrupt must not be reported as a failed MFA. | 50058, 50140, 50072, 50079, 50076 would be shown as failures today. |
| Confidence is CONFIRMED whenever a record has an error code. | CONFIRMED only when the event states it; LIKELY needs two or more listed pieces of evidence. | Needs a rule engine with evidence ids. |
| Explanations are hard-coded C# text. | Playbooks live in `data/seed/signin-playbooks.json`, each `status: draft-pending-SME`. | Move to JSON. |
| Existing codes **not in the spec table**: 50034, 50097, 50158. | "Do not invent error-code meanings." | I will not carry them into the playbook file. They fall into "other" (code and Microsoft's reason as written) until an SME confirms. |
| Existing wording differs from the spec for 50053 (says only "locked after too many attempts"; spec: also malicious IP, read the failure reason) and 50079 (says "no method registered"; spec: MFA required, registration or federated claim needed). | The spec table wins. | Use the spec wording only. |
| Spec codes **missing** from the code: 50058, 50140, 50072, 53002, 530032, 500121. | Spec section 6. 500121 is marked "not verified against the reference page; SME to confirm". | Add all as `draft-pending-SME`; show 500121 with that caveat. |
| Report-only results are not separated. | Report-only never explains a block; shown apart. | New field, new rule, test 10. |
| A failure followed by a success is only stated when the last attempt succeeded. | Stated whenever a success follows a failure in the window. | Adjust. |

### 3.4 Audit
| Spec | Today | Gap |
|---|---|---|
| Fields: caller oid, subject oid, tenant, case id, window, action (lookup, search, view, analyze, export, denied), result count, time. | `AuditEvent` has fixed columns (`UserObjectId`, `UserDisplayName`, `PackageId`, `Decision`, `Comment`, `Outcome`). Investigation stores a hash of the subject, not the oid, in `PackageId`. | Add optional fields to `AuditEvent` and include them in `AuditHash.Compute` **only when present**, so existing chains still verify. Subject oid replaces the hash, as the spec says. |
| Audit read: `ProductAdmin`. | `GET /api/audit` and `/audit/verify` are open to `Viewer`, and the Approval page shows the audit list to everyone. | Restrict investigation events to `ProductAdmin` (default, see Q5). |
| 90-day retention, rotate files, carry last hash forward. | One file, never trimmed. `Append` re-reads the whole file each time (cost grows with size). | Add rotation (by month, first event of a new file carries the previous last hash) and a retention job; keep `Verify()` across files. |
| "Persistent path in hosting". | `Audit:Path` defaults to `data/audit.jsonl` under the app folder. A zip deploy can overwrite it. | Hosting setting, not code. List in the deployment note. Two instances sharing one path race (already seen in tests). |
| Denied actions are audited. | Not audited today. | Add. |

### 3.5 Access control (R3, R4, R11)
- No "assigned scope" exists. New options `Investigations:AllowedGroupIds`, `Investigations:AllUsers` (empty list and false means nobody can be searched).
- Group membership check must be a GET. `POST /users/{id}/checkMemberGroups` is not allowed by `ReadOnlyGuardHandler` and I do not want to add a POST exception. Plan: `GET /users/{id}/transitiveMemberOf/microsoft.graph.group?$select=id`, then intersect with the allowed list. **Unverified** until the probe.
- "Other-tenant token": `DevAuthHandler` issues no `tid` claim, so this test cannot use it. Plan: an explicit `tid` check against `Graph:TenantId` in the investigation routes (when the claim is present, it must match; in Entra mode a missing claim is refused) and a test host that issues a wrong `tid`.
- Out-of-scope and unknown subject must give the same 403 with no details. A case belongs to its creator; another user gets the same 404 as a missing case.

### 3.6 Search inputs
- `AppFilter` is a fixed list of six apps. The spec wants a configurable alias list for Teams (web, desktop, mobile names seen in the test tenant): `Investigations:SignIn:AppAliases`. The real alias names are **unknown until the probe**.
- The window rule changes: default ±30 minutes around a time, in the browser's time zone, shown and editable; maximum 7 days per search (today 30).
- Event cap 200 with a "truncated" notice (today 300). Paging by `@odata.nextLink` already exists.
- Windows hosts and IANA zone names (such as `Asia/Kolkata`) work through .NET's ICU support, but the deployed host should be tested.

### 3.7 Throttling (R10)
`RestReader` waits and retries up to four times, up to 30 s each (up to about 2 minutes per call) and then throws without the `Retry-After` value. The spec wants one shared limiter (about 5 reporting calls per 10 s per app per tenant), `Retry-After` honoured, then a partial result with a reason. Plan: a small limiter used only by the sign-in reader, `GraphReadException` gains a throttled flag and the retry-after value, and the reader returns a "throttled" state. The posture refresh does not call `auditLogs/signIns` today (it reads `signInActivity` on guest users only), so there is no clash now. A test must keep it that way.

### 3.8 Error states must not be merged
`GraphSignInReader` maps every 401/403 to "AuditLog.Read.All + Directory.Read.All missing" and adds a licence note. The spec lists eight states that must stay distinct (no events, no permission, no licence, outside retention, throttled, connector off, user not found, out of scope). Today permission and licence are indistinguishable because the exception drops Graph's error code. Plan: capture only the short Graph error `code` string (allow-listed pattern, never the message or payload) so licence and permission can be told apart. **Unverified**: the exact code values come from the probe.

### 3.9 Smaller points
- `ConsistencyLevel: eventual` is sent on every request. Probably harmless on `signIns`; confirm in the probe.
- R2: device lookup by `azureADDeviceId` is Sprint 3. The existing device reader does not do it.
- R1: v1.0 returns interactive sign-ins only. The existing limit text already says so; the new screen must repeat it and point to the portal's non-interactive tab.
- Logging: `GraphReader` logs path only (no query string), which is within the spec. A GUID in a path (`/users/{id}`) is logged; it is an object id, not a UPN. Needs your OK (Q6).
- R5 mismatch to note for Sprint 3: the spec says the Approver is `ProductAdmin`, but the existing change workflow lets `Consultant` decide on someone else's request. Sign-in change drafts (Sprint 3) will need a stricter rule.

## 4. Decisions for you (defaults shown; I will build the default unless you say otherwise)

| # | Question | Default |
|---|---|---|
| Q1 | Spec D1 to D6. | As written in the spec. D6 means fake Graph only until you approve a test tenant. |
| Q2 | Does the test tenant have Entra ID P1 or P2, and is it a tenant you may read sign-ins from? | Unknown. Needed before the probe. |
| Q3 | Approve the Phase 0 probe on the test tenant (read-only GETs listed in 6)? | **Not run.** Waiting for your written approval. |
| Q4 | What happens to the chat path? | Keep it working. In Phase 2 the new case service backs it, and the answer gets an "Open the investigation screen" link with fields prefilled. Retire the old analyser at that point. |
| Q5 | Existing audit page and `/api/audit`. | Hide investigation events from everyone but `ProductAdmin`; keep change-request events visible as now. |
| Q6 | Is a GUID (object id) in a log line acceptable? | Yes. No UPN, IP or payload. |
| Q7 | Flag name. | New `Investigations:SignIn:Enabled` (default false), separate from `Advisor:UserLevelEvidence`. The new routes also require the chosen scope options. |

## 5. Permissions and licences

No new Graph permission is needed beyond what the Policy Advisor guide already lists. Whether each one is **granted and consented** in the test tenant is unverified, because nothing has run live.

| Need | Permission | In the guide already? | Notes |
|---|---|---|---|
| Find user | `User.Read.All` | Yes | |
| Scope check | `GroupMember.Read.All` (and `User.Read.All` for `transitiveMemberOf`) | Yes | Probe confirms. |
| Sign-ins | `AuditLog.Read.All`; `Directory.Read.All` only if the probe shows it | Yes | Existing code asks for both; the probe decides. |
| Applied CA in the sign-in | Spec: `Policy.Read.ConditionalAccess` or `Policy.Read.All` | `Policy.Read.All` yes | Prefer the narrower one if the probe shows it works. |
| Current CA configuration | same | same | Labelled "as it is now" (R8). |
| Device (Sprint 3) | `DeviceManagementManagedDevices.Read.All` | Yes | |
| Policy changes (P1 item) | `AuditLog.Read.All` (`directoryAudits`) | Yes | |

Licences: the sign-in log API needs Entra ID P1 or P2 (spec; also stated in the existing code). Retention is about 30 days with P1/P2 and shorter otherwise (spec; the existing text says 7 days without P1/P2). Both are to be confirmed in the tenant.

## 6. Probe plan (only after your written approval)
Read-only GETs by one named test user, narrow window, results kept only as field names and counts in a note (no user data copied into the repo):
1. `/v1.0/users?$filter=userPrincipalName eq '...'&$select=id,displayName,userPrincipalName,accountEnabled` (permission).
2. `/v1.0/users/{id}/transitiveMemberOf/microsoft.graph.group?$select=id` (scope check works as a GET).
3. `/v1.0/auditLogs/signIns?$filter=userId eq '{id}' and createdDateTime ge ... and createdDateTime le ...&$top=5` (permission, licence, field names: `correlationId`, `status.additionalDetails`, `appliedConditionalAccessPolicies[].result` values including report-only, `deviceDetail`, `authenticationRequirement`, app display names for Teams, Graph error `code` for a missing licence or permission).
4. `/v1.0/identity/conditionalAccess/policies/{id}` for one id seen in step 3 (permission).
5. Observe the retention edge and the throttle headers on a deliberate burst of at most 5 calls.
Not run. The `ReadOnlyGuardHandler` is active, so a write cannot be sent by accident.

## 7. Plan for Phase 1 (Sprint 1: ENT-01 to 04 plus the access-control and audit base of ENT-11)

Behind `Investigations:SignIn:Enabled=false`. Fake Graph only. No AI calls. No diagnosis rules yet (Phase 2); Phase 1 shows the events, the exact error code and reason as Microsoft wrote them, and the applied CA result as evidence.

**Backend: new**
| File | Purpose |
|---|---|
| `Core/Investigations/SignInCase.cs` | `SignInCase`, `SignInEvent` (spec shape), `EvidenceStatus`, state enum for the eight never-merged states. |
| `Core/Investigations/InvestigationOptions.cs` | `Enabled`, `AllowedGroupIds`, `AllUsers`, `AppAliases`, window defaults, event cap. |
| `Core/Investigations/SubjectScope.cs` | Lookup and scope check, same 403 for unknown and out-of-scope. |
| `Core/Investigations/SignInCaseService.cs` | lookup, search, view event; builds the interpreted-scope line; ids and ownership. |
| `Core/Investigations/CaseStore.cs` | In-memory, 60 minutes, owner-bound, 404 for others. |
| `Core/Investigations/InvestigationAudit.cs` | Writes lookup / search / view / denied events. |
| `Connectors/Graph/GraphSignInSource.cs` | Reader with the extra fields, role-aware projection of IP and location, paging, cap 200, throttle limiter, distinct error states. |
| `Connectors/Graph/ReportingLimiter.cs` | Shared limiter, honours `Retry-After`. |
| `Api/SignInEndpoints.cs` | `POST /api/investigations/signin/users/lookup`, `POST /search`, `GET /events/{id}?caseId=`; `Consultant` policy, new rate-limit policy, `tid` check. |
| `Infrastructure/FakeGraph/*` | Fixture-driven fake reader (invented users at example.com) for the 13 tests. |

**Backend: changed**
`Core/Models.cs` (`AuditEvent` optional fields), `Core/DemoService.cs` (`AuditHash.Compute` includes new fields only when present), `Connectors/Graph/GraphReader.cs` (throttle info and Graph error `code` on `GraphReadException`), `Infrastructure/ServiceCollectionExtensions.cs` (register services and options), `Api/Program.cs` (rate-limit policy), `Api/Endpoints.cs` (hide investigation audit events from non-`ProductAdmin`), `appsettings.json` (new section, default off), the existing sign-in reader test (deliberate change, see 3.2).

**Frontend: new**
`pages/InvestigateSignIn.tsx` and `components/signin/*` (question bar, picker, timeline, event panel, states), route in `app/router.tsx`, link from the Advisor, API calls and types in `api/`, mock in `api/mock.ts`. Keyboard-usable timeline and picker, `aria-live` for status, axe test, stacked layout under 900 px. Sprint 3 buttons hidden.

**Tests in Phase 1** (of the spec's 13): 1 (CA evidence shown, named policy only from a `failure` entry), 4 (no CA permission: partial, no policy name), 5 (several matches), 6 (no events states), 7 (Viewer, out-of-scope, unknown, wrong tenant, another user's case), 8 (device not applicable until Sprint 3), 11 (429 then partial), 12 (logs and audit contain no UPN, IP or payload), 13 (no AI call). Tests 2, 3, 10 and 9 follow in Phase 2/3 with the rules.

**Phase 2 preview**: playbook JSON (20 spec rows, all `draft-pending-SME`), diagnosis rules and certainty, chat entry with prefilled link, export (JSON, CSV with cell neutralisation, print view), audit rotation and 90-day trimming, remaining audit actions.

## 8. Risks
- Everything about real Graph behaviour (field names, error codes, Teams app names, retention, scope check as a GET) is unverified until the probe is approved and run.
- The spec's 5-second and 10-second targets depend on throttling and cannot be promised; measure in the probe.
- Playbooks and the 500121 meaning need an identity SME before any wording is trusted.
- In-memory cases and the single audit file do not survive a scale-out or a restart.
