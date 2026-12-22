# HexaControl 360: Policy Advisor implementation spec (v0.1 draft, 2026-12-22)

Audience: Claude Code, working in the existing HexaControl 360 repo.
Sources: `HANDOFF.md` (what is built), `Engineer_Questions_Developer_Requirements.docx` v1.0 (what is wanted), `hexacontrol-mvp-spec` skill (guardrails).

## 0. How to use this file

1. Put it in `docs/POLICY_ADVISOR_SPEC.md`.
2. The handoff says the project is not a git repo. Run `git init`, check `.gitignore` covers secrets, `data/*.jsonl` and build output, and commit before any change.
3. Read this file, `HANDOFF.md` and the skill. Then inspect the code. Where code and handoff disagree, the code wins; report the difference.
4. Do one phase at a time (section 9). Show a plan, implement, run tests, report, stop.

## 1. Goal

Turn `/advisor` from a policy suggestion chat into an engineering assistant that:
- answers tenant questions from live, read-only evidence,
- investigates a problem (sign-in, device, policy change),
- produces reports with export,
- prepares a change for human approval.

Release rule: a generic answer without tenant evidence fails a tenant question. Anything that claims a change was deployed fails.

## 2. Keep what exists (extend, do not rewrite)

`AdvisorEngine`, `catalogue.json`, `guidance.json`, `NarrativeGuard`, `AdvisorChatService`, Azure OpenAI client, read-only agent tools, change-request workflow (hash, separation of duties, hash-chained audit), `Advisor.tsx`, `AdvisorOutput.tsx`, `useAdvisorChat`, `ReadOnlyGuardHandler`, evaluation set.

## 3. Decisions needed from the Product Owner

The requirements ask for user-level detail. The current build is aggregate-only (NFR-06). Until decided, use the default shown.

| # | Decision | Default for build |
|---|---|---|
| D1 | May the Advisor show names, UPNs, sign-ins and device names? | Yes, on screen and in exports only, for `Consultant` and `ProductAdmin`. Never to the AI, never in logs. Behind `Advisor:UserLevelEvidence` = false until approved. |
| D2 | App-only access, or delegated (on-behalf-of) so the engineer's own Entra roles apply? | App-only plus app roles for the pilot. Delegated before wider use. |
| D3 | Written approval to run Live on the real tenant (NFR-02) | Build and test with fake Graph until confirmed. |
| D4 | General how-to answers: curated library only, or live Microsoft documentation search? | Curated `guidance.json` only. |
| D5 | Uploaded log analysis (P2) | Not built. |
| D6 | Who may export? | Same roles as D1; every export audited. |

## 4. Request types

Every message is classified into exactly one. The UI shows it as a badge.

| Type | Example | Answer comes from | AI's part |
|---|---|---|---|
| `GENERAL_KNOWLEDGE` | How do I block a URL in Defender? | `guidance.json` | Explain; label "Documentation, not your tenant" |
| `TENANT_QUERY` | Which licences are assigned to Finance? | Graph connectors | Classify only |
| `INVESTIGATION` | Why could this user not sign in to Teams? | Sign-in and audit logs | Classify only |
| `REPORT` | Windows compliance report | Connectors, export | Classify only |
| `CHANGE_DRAFT` | Block example.com | Engine and catalogue | Select scenario, narrate |

Ambiguous target (user, group, URL, app, time range, goal): ask one clarifying question with choices. Unsupported: say what is missing and give a manual admin procedure from the library; if none exists, say so.

## 5. Privacy and safety rules (non-negotiable)

1. Read-only. No new write calls. No "Deploy" or "Apply".
2. **Tokenise before the AI.** Server replaces emails, UPNs, URLs, IPs, GUIDs and picked users, groups and devices with `{user1}`, `{group1}`, `{url1}`. The token map stays in server memory for the session.
3. Person and group names are chosen with a picker (`@` in the composer), because free-text names cannot be redacted reliably. If a tenant question names someone without a picked entity, do not call the AI; ask the user to pick.
4. User-level rows go from connector to engine to UI. They never enter a prompt, tool result or history sent to the AI. History sent to the AI holds tokenised text and aggregate summaries only.
5. Root-cause text for user-level investigations is built from **deterministic templates** (error code, failed control, next check), not by the AI.
6. Tenant strings (names, failure reasons, policy names) are untrusted: render as text, never as HTML or instructions.
7. Escape all values placed in OData `$filter`. Validate domains and time ranges.
8. CSV export: prefix cells starting with `= + - @`, tab or CR with `'`. Do not store export files on the server.
9. Audit every investigation and export: caller object id, request type, hashed target, row count, time, outcome. No names, prompts or results.
10. Role checks on the server for every endpoint, not only in the UI. Rate limit per user.
11. No numbers in AI text unless supplied by the engine (keep `NarrativeGuard`).

## 6. Answer contract

One shape for every answer, so the UI has one card layout.

```ts
interface AdvisorAnswer {
  requestType: 'GENERAL_KNOWLEDGE'|'TENANT_QUERY'|'INVESTIGATION'|'REPORT'|'CHANGE_DRAFT';
  status: 'answered'|'needs_clarification'|'partial'|'unsupported'|'error';
  headline: string;                 // direct answer, one or two sentences
  confidence: 'confirmed'|'likely'|'unknown';
  evidence: { workload: string; source: string; collectedAt: string;
              scope: string; missingPermissions: string[]; limits: string[] }[];
  blocks: (Metrics | Table | Timeline | Steps | PolicyDraft | Links)[];
  unknowns: string[];               // what could not be checked, and why
  nextActions: { label: string; kind: 'ask'|'export'|'draft'|'portal_link'; value: string }[];
  context: { userToken?: string; groupToken?: string; from?: string; to?: string; eventId?: string };
}
```

Rules:
- `confirmed` needs a direct record. `likely` is a hypothesis and lists its evidence. Otherwise `unknown`.
- Empty result is not the same as "no permission", "no licence", "outside retention" or "not collected". Say which.
- Tables page at 50 rows and show the total and whether it was truncated.
- `context` lets follow-ups ("and last week?", "which policy blocked it?") work.

Backend: extend `POST /api/advisor/chat` to return this shape (keep existing fields until the UI has moved). Add `GET /api/advisor/lookup?type=user|group|device&q=` for the picker and `GET /api/advisor/answers/{id}/export?format=csv` (only the caller's own answer, expires with the session cache).

## 7. P0 flows

Permissions are application permissions to confirm with a probe before building.

### 7.1 Sign-in troubleshooting
- Read: `GET /v1.0/auditLogs/signIns` filtered by user and time.
- Needs: `AuditLog.Read.All`, `Directory.Read.All`, `Policy.Read.All` (without a CA read permission, applied policies are omitted), Entra ID P1 or P2.
- "Yesterday" uses the browser's time zone; show the exact range and zone.
- Filter for Teams by application name, including related Teams client names.
- v1.0 is expected to return interactive sign-ins only: confirm, and state it in `limits`.
- Output: headline, timeline of attempts, error code and reason, applied CA policies with result, next safe checks.
- No matching events: say so, with retention and coverage limits. Never guess a cause.

### 7.2 Licence lookup by group or user
- Read: group members (`transitiveMembers`) with `$select=id,displayName,userPrincipalName,accountEnabled,assignedLicenses`; `subscribedSkus` for SKU and service-plan names.
- Needs: `User.Read.All`, `GroupMember.Read.All`, `Organization.Read.All` or equivalent for SKUs.
- Output: member count, counts per SKU, disabled service plans, exceptions (no licence, disabled account with licence, E3 where E5 expected), table, CSV.
- "Missing required licence" needs a rule saying what is required. Ask the user; do not assume E5.

### 7.3 Intune Windows compliance report
- Read: `GET /v1.0/deviceManagement/managedDevices` for Windows.
- Needs: `DeviceManagementManagedDevices.Read.All`.
- Output: compliant / non-compliant / other-or-unknown (list the raw states), last sync, stale over 30 days, filters, CSV (Excel later).
- Totals must equal the sum of the states.

### 7.4 URL or domain block draft
- Add a catalogue scenario (next free id), `status: draft-pending-SME`.
- Clarify first: which devices, block or warn or audit, and is the goal URL access or sensitive-data upload (the second is Purview, a different scenario).
- Check and show: Defender for Endpoint licence; Defender Antivirus state; network protection in block mode (non-Microsoft browsers); SmartScreen (Edge); "Custom network indicators" enabled; onboarded devices; existing indicators if readable. Anything not readable is `unknown`, with the portal step to check it by hand.
- State the limits: a full URL path over HTTPS is not blocked in non-Microsoft browsers (domain level only); changes can take a while to reach devices; unmanaged devices are not covered.
- Output: draft, impact, test steps, rollback (remove indicator), "Send for approval" through the existing workflow. No indicator is created.

### 7.5 Also P0
- General how-to and concept questions: library answer with link and the "Documentation, not your tenant" label.
- "Is my tenant ready to enforce this?": reuse readiness for the selected scenario, showing unknowns.

P1 and P2 (not now): CA policies for a user, user's devices, security activity review, "who changed this policy" (`directoryAudits`), Defender incident analysis, device non-compliance reasons, more reports, log upload. The answer card already supports them.

## 8. Screen design

### Layout (desktop, 1200px and wider)

```
+------------------------------------------------------------------------------+
| Policy Advisor        [Live tenant · read-only]              Role: Consultant|
+-------------+---------------------------------------------+------------------+
| START HERE  | You: Why could @Alex not sign in to Teams?  | EVIDENCE         |
| Investigate | +-----------------------------------------+ | Source: Entra    |
| Look up     | | INVESTIGATION          Confirmed        | | Collected: 17:42 |
| Report      | | Blocked: a compliant device is required | | Scope: 1 user,   |
| Draft change| | [timeline of attempts]                  | |   yesterday IST  |
| Ask how-to  | | What we could not check                 | | Missing access:  |
|             | | [Check device] [Export] [Portal]        | |   none           |
| RECENT      | +-----------------------------------------+ | Limits           |
| (this visit)|---------------------------------------------|                  |
|             | [context chips: Alex x | Yesterday x]       |                  |
|             | Ask about your tenant... (@ to pick)  [Ask] |                  |
+-------------+---------------------------------------------+------------------+
```

- Widths: left 220px, right 280px, centre fluid (reading width max 760px).
- 768 to 1199px: left rail becomes a row of chips; evidence folds under each answer.
- Below 768px (to 320px): one column; evidence behind a "Sources and limits" button; tables become stacked rows.

### Answer card, always in this order
1. Type badge and confidence.
2. Headline: the direct answer in plain English.
3. Main block: table, timeline, metrics or policy steps.
4. "What we could not check".
5. Actions (at most three).
6. Technical details, collapsed (error codes, ids, endpoint names).

### Change draft
A stepper inside the card: Investigate, Validate, Draft, Preview, Submit. It ends at "Waiting for approval", with the text "Nothing has changed in your tenant."

### States to design
Empty (five starter prompts by task), loading with the current step ("Reading sign-in logs"), clarification with choice buttons, partial, no permission (name it and who grants it), no data, sample data (amber), error with retry, role not allowed.

### Style and accessibility
- Reuse tokens in `styles/app.css`. White cards, one accent colour. Status colours only for status, always with a word or icon.
- Plain language first; the user is not assumed to know Entra or Intune terms.
- `aria-live="polite"` for new answers, keyboard-usable picker and chips, visible focus, real table headers, axe check on the page.
- Recent questions live in memory only (no browser storage).

### Components
`AdvisorShell`, `TaskRail`, `Composer` (with `EntityPicker`), `ContextChips`, `AnswerCard`, `EvidencePanel`, `blocks/{Metrics,DataTable,Timeline,PolicySteps,Links}`, `ChangeStepper`. Move the current `AdvisorOutput` content into `PolicySteps` and `ChangeStepper`.

## 9. Phases

| Phase | Deliver | Done when |
|---|---|---|
| 0 | Inspect code, git baseline, permission probe, gap note | Every permission in section 7 marked granted or missing |
| 1 | Answer contract, new screen layout, tokeniser, role checks, knowledge and change answers moved over | Existing tests pass; tokeniser tests prove no identifier reaches the AI |
| 2 | Sign-in troubleshooting with picker | Test 1 |
| 3 | Licence lookup and CSV | Test 2 |
| 4 | Intune compliance report and CSV | Test 3 |
| 5 | URL block scenario and submit | Test 4 |
| 6 | Readiness question, evaluation set, accessibility, docs | All tests and checks below |

## 10. Acceptance tests

1. "Why could {user} not sign in to Teams yesterday?": matching events, exact error, applied CA result if permitted, evidence-qualified explanation, next checks.
2. "Which licences are assigned to Finance?": group scope, SKU and service-plan counts, exceptions, export.
3. "Generate Windows Intune compliance report": scoped data with status and last sync, downloadable file.
4. "Block example.com": asks scope first, then supported proposal, prerequisites, impact, draft and approval package. No deployment.

Also:
5. Fake AI client records every payload: no email, UPN, name, device name or IP appears.
6. Logs and audit contain no identifiers from the test data.
7. A Viewer gets 403 on user-level queries, lookup and export.
8. A 403 from Graph shows the missing permission, not "no results".
9. A tenant question never returns a library-only answer.
10. Injection text inside a tenant field or user message changes nothing.
11. CSV formula-injection cases are neutralised.
12. Extend the evaluation set with at least 4 cases per request type, including ambiguous and off-topic.

Use fake Graph responses with invented identities (`example.com`) for all tests.

## 11. Out of scope

Tenant writes, automatic remediation, log upload, delegated sign-in (until D2), Purview policy configuration, multi-tenant.
