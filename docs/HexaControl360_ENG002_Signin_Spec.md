# ENG-002: Entra sign-in troubleshooting, implementation spec (2026-12-22)

Sources: ENG-002 functional specification v1.0 (proposed), `HANDOFF.md`, `hexacontrol-mvp-spec` skill, `docs/POLICY_ADVISOR_SPEC.md` if present.
For sign-in troubleshooting this file replaces section 7.1 of the Policy Advisor spec. Where the existing code disagrees with `HANDOFF.md`, the code wins; report the difference.

## 1. Goal

"Why was {user} blocked from Teams yesterday around 10:30?" returns the matching sign-in events, the exact error, the applied Conditional Access (CA) result when permitted, a diagnosis labelled CONFIRMED, LIKELY or UNKNOWN, safe next checks and an exportable case. A generic explanation of CA is a failure. Read-only: no tenant writes.

## 2. Corrections and gaps resolved from v1.0

| # | Issue in v1.0 | Resolution here |
|---|---|---|
| R1 | v1.0 `signIns` returns interactive sign-ins only. Teams failures can be non-interactive (token refresh), which needs beta | v1.0 only. Every result states this limit and points to the portal's non-interactive tab. Beta is a later decision (D4) |
| R2 | Sign-in `deviceDetail.deviceId` is the Entra device ID, not the Intune managed device ID, so `managedDevices/{id}` will not match | Query `managedDevices?$filter=azureADDeviceId eq '{id}'` |
| R3 | "Underlying Entra permissions" of the engineer cannot be enforced with app-only access | App roles plus a server-side subject scope now; delegated (on-behalf-of) later (D1) |
| R4 | "Assigned scope" is not defined | `Investigations:AllowedGroupIds`; empty means nobody unless `Investigations:AllUsers=true` |
| R5 | Four new roles versus three existing ones | Investigator and Security reviewer = `Consultant`; Approver = `ProductAdmin`; Viewer unchanged (D2) |
| R6 | "Interrupted" is not a Graph status | Derived from the error-code table in section 6 |
| R7 | "Around 10:30" has no window | Default 30 minutes either side, in the browser's time zone, shown and editable |
| R8 | Current CA configuration may differ from what applied at sign-in time | Show applied result from the event as evidence; label current configuration "as it is now" |
| R9 | Case storage, retention and redaction undefined | Section 8 |
| R10 | Reporting API throttling is tight and shared by the whole app | Section 5; the 5 s target is for a narrow window, not guaranteed |
| R11 | "Cross-tenant" test in a single-tenant app | Test a subject not found in the tenant, one outside scope, and a token from another tenant |

## 3. Decisions for the Product Owner (build with the default)

| # | Decision | Default |
|---|---|---|
| D1 | App-only or delegated Graph access | App-only for test tenant; delegated before production |
| D2 | Separate Investigator / Security reviewer roles | No; map as R5 |
| D3 | Show IP and location | IP and country/city for `Consultant` and `ProductAdmin`; excluded from export unless ticked |
| D4 | Beta endpoint for non-interactive sign-ins | No |
| D5 | Case and audit retention | Case 60 minutes in memory; audit 90 days |
| D6 | Written approval for Live on a real tenant (NFR-02) | Not assumed. Fake Graph, then approved test tenant |

Feature flag `Investigations:SignIn:Enabled`, default false. Test-tenant prerequisite: Entra ID P1 or P2.

## 4. Scope

| Release | Requirements |
|---|---|
| Sprint 1 | ENT-01, 02, 03, 04, plus the access control and audit base of ENT-11 (never ship lookup without them) |
| Sprint 2 | ENT-05, 06, 09, rest of 11 |
| Sprint 3 (optional) | ENT-07, 08, 10 |

Out of scope: password reset, account changes, disabling CA, bypassing MFA, policy writes, free-form Graph queries, PowerShell.

## 5. Graph access (all GET)

| Purpose | Call | Permission (probe to confirm) |
|---|---|---|
| Find user | `/v1.0/users` by exact UPN or `startsWith`, max 10, `$select=id,displayName,userPrincipalName,accountEnabled` | `User.Read.All` |
| Scope check | member check against allowed groups | `GroupMember.Read.All` |
| Sign-ins | `/v1.0/auditLogs/signIns?$filter=userId eq '{id}' and createdDateTime ge {from} and createdDateTime le {to}` | `AuditLog.Read.All`; `Directory.Read.All` if the probe shows it is needed |
| Applied CA | `appliedConditionalAccessPolicies` in the sign-in | `Policy.Read.ConditionalAccess` or existing `Policy.Read.All` |
| Current CA config | `/v1.0/identity/conditionalAccess/policies/{id}` | same |
| Device (Sprint 3) | R2 filter | `DeviceManagementManagedDevices.Read.All` |
| Policy changes (P1) | `/v1.0/auditLogs/directoryAudits` | `AuditLog.Read.All` |

Rules:
- Bounded window, maximum 7 days per search; follow `@odata.nextLink`; cap at 200 events and say when truncated.
- Plan for about 5 reporting requests per 10 seconds per app per tenant: one shared limiter, honour `Retry-After`, return partial results with a reason. Do not run this from the background posture refresh.
- Filter app name in code, using a configurable alias list for Teams (and Teams web/desktop/mobile names seen in the test tenant).
- Escape OData values. `ReadOnlyGuardHandler` stays unchanged.
- Retention: about 30 days with P1/P2 (confirm in tenant). A request outside it is reported as such. Recent sign-ins can take time to appear; say so when the window is within the last hour.

Never merge these states: no events, no permission, no licence, outside retention, throttled, connector off, user not found, out of scope.

## 6. Diagnosis rules (deterministic, no AI)

Keep in `data/seed/signin-playbooks.json`, each entry `status: draft-pending-SME`.

| Code | Category | Meaning to show | First safe check |
|---|---|---|---|
| 0 | Success | Sign-in succeeded | None |
| 50126 | Credential | Wrong user name or password | Confirm the account typed; password self-service |
| 50055 | Credential | Password expired | Reset through the normal process |
| 50053 | Lockout or risk | Locked after repeated attempts, or malicious IP | Read the failure reason to tell which |
| 50057 | Account | Account disabled | Confirm with identity owner why |
| 50105 | App assignment | User not assigned to the app | Review app assignment |
| 65001 | Consent | Consent missing | Review app consent with an admin |
| 50058 | Interrupted | No usable sign-in session; often normal | Look for a later success |
| 50140 | Interrupted | "Keep me signed in" prompt | Normal; look for a later success |
| 50072 | Interrupted | MFA registration needed | Check authentication methods registration |
| 50079 | Interrupted | MFA required; registration or federated claim needed | Check registration or federation |
| 50076 | Interrupted | MFA required | Look for the following attempt |
| 50074 | MFA not passed | Strong authentication required and challenge not passed | Check registered methods |
| 53000 | Device (CA) | Policy needs a compliant device | Check device compliance in Intune |
| 53001 | Device (CA) | Policy needs a domain-joined device | Check join state |
| 53002 | App (CA) | App is not an approved client app | Check which client was used |
| 53003 | CA block | Blocked by Conditional Access | Read the applied policies |
| 530032 | Security policy | Blocked by a security policy | Read the failure reason |
| 500121 | MFA | Not verified against the reference page; SME to confirm | Read the failure reason |
| other | Unknown | Show code and Microsoft's failure reason as written | Look up the code |

Certainty:
- CONFIRMED: the event states it (code and reason, or an applied policy with result `failure`). Name a CA policy only from such an entry.
- LIKELY: inference from two or more pieces of evidence, listed.
- UNKNOWN: missing or ambiguous data. Say what is missing.
- `reportOnly*` results never explain a block; show them separately.
- 53xxx without readable policy detail: say CA details are unavailable; do not name a policy.
- Never infer a failed MFA from an "MFA required" interrupt.
- A failure followed by a success within the window is stated.
- No events: report window, filters, retention, interactive-only limit and permissions. Never "the user had no issue".

Playbooks: portal path (static `*.microsoft.com` links only), prerequisite, user impact, how to validate. No advice to disable or broadly exclude from a protection.

## 7. API

All under `/api/investigations/signin`, `Consultant` or `ProductAdmin`, rate limited. Identifiers go in POST bodies, not query strings.

| Route | Purpose |
|---|---|
| `POST /users/lookup` | Resolve a user inside scope |
| `POST /search` | Creates a case, returns interpreted scope and events |
| `GET /events/{id}?caseId=` | Event evidence; must belong to the caller's case |
| `POST /analyze` | Diagnose 1 or more selected events (more than one is marked multi-event) |
| `POST /{caseId}/followup` | Sprint 3 |
| `POST /{caseId}/export` | JSON, CSV, or print view for PDF |
| `POST /{caseId}/change-draft` | Sprint 3; uses the existing `/changes` workflow |

A case belongs to its creator; anyone else gets the same 404 as a missing case. Out-of-scope subject: 403 with no user details, and the same response for a subject that does not exist.

```ts
interface SignInCase {
  caseId: string; tenantId: string; subjectUserId: string;
  windowUtc: { from: string; to: string }; timeZone: string; appFilter?: string;
  events: SignInEvent[]; selectedSignInIds: string[];
  evidenceStatus: 'COMPLETE'|'PARTIAL'|'UNAVAILABLE';
  findings: { type: string; certainty: 'CONFIRMED'|'LIKELY'|'UNKNOWN'; rank: number;
              evidenceIds: string[]; summary: string }[];
  recommendedChecks: { text: string; portalUrl?: string; validate: string }[];
  limitations: string[]; missingPermissions: string[];
  collectedAt: string; changeStatus: 'NOT_DEPLOYED';
}
interface SignInEvent {
  id: string; timeUtc: string; app: string; client?: string; correlationId?: string; requestId: string;
  outcome: 'success'|'failure'|'interrupted'; errorCode: number; failureReason?: string; additionalDetails?: string;
  caStatus?: string; caPolicies: { name: string; result: string; grantControls: string[]; sessionControls: string[] }[] | null; // null = unavailable
  ip?: string; location?: string; deviceId?: string; deviceName?: string;
  requirement?: string;
}
```

## 8. Privacy, audit, export

- No user, event or token data in any AI prompt. In Sprints 1 and 2 this feature makes no AI calls: parsing, diagnosis and text are deterministic. If a later phase adds AI for wording or follow-up intent, tokenise identifiers first and keep a test that proves it.
- Chat entry: the Advisor recognises a sign-in question with deterministic rules, before any AI call, and opens this screen with the fields prefilled. The user confirms the interpreted scope before the query runs.
- Cases: server memory only, 60 minutes, no browser storage.
- Audit (existing hash-chained file, persistent path in hosting): caller object id, subject object id, tenant, case id, window, action (lookup, search, view, analyze, export, denied), result count, time. No UPN, IP, payload or token. Audit read access: `ProductAdmin`.
- If 90-day trimming would break the hash chain, rotate files and carry the last hash forward.
- Logs: path, status, duration, correlation id only.
- Export: tenant, investigator, window, event ids, source timestamps, findings, checks, limitations, redaction rules applied. IP/location off by default. Neutralise CSV cells starting with `= + - @`, tab or CR. Do not store exports.
- `failureReason`, `additionalDetails`, policy, app and device names are untrusted text: render as text only.

## 9. Screen

Route `/investigate/signin`, linked from the Advisor. Reuse tokens in `app.css`.

```
Ask My Tenant: [ question ........................................ ] [Read it]
[User picker] [Date] [Time ± 30 min] [Time zone] [App] [Correlation ID]  [Search]
Searching: <name>, 21 Dec 10:00-11:00 IST (04:30-05:30 UTC), app Teams
+----------------------+-------------------------------+---------------------------+
| TIMELINE             | SELECTED EVENT                | WHAT HAPPENED?            |
| 10:28 Failed         | Error code and reason         | [CONFIRMED]               |
| 10:31 Interrupted    | Client, device, IP            | One plain-English answer  |
| 10:34 Success        | Applied CA policies + result  | Check these next (max 3)  |
| (UTC and local, app) | Report-only, listed apart     | Portal links, limitations |
+----------------------+-------------------------------+---------------------------+
[Refresh evidence] [Export] [Create change draft] [Submit for approval]
```

- One match: select it. Several: the user picks, or chooses "analyse all".
- Under 900px: stacked, with "What happened?" first after an event is picked.
- Badges use word plus icon. No green "healthy" for empty data.
- States: not enabled, role denied, missing input (ask one question), ambiguous user, loading, partial, throttled with retry, no permission, no events, error.
- Keyboard-usable timeline and picker, `aria-live` for the diagnosis, axe check.
- Sprint 3 buttons are hidden until built.

## 10. Phases (stop after each)

| Phase | Work |
|---|---|
| 0 | Inspect code; git baseline; permission, licence and field probe on the test tenant (only if approved); report gaps. No feature code |
| 1 | Sprint 1: fake Graph fixtures, scope and audit base, lookup, search, timeline, event view, CA evidence |
| 2 | Sprint 2: playbooks, diagnosis, chat entry, export, audit completion |
| 3 | Only when asked: follow-ups, Intune correlation, change draft |

## 11. Tests (fake identities under example.com)

1. CA block with named policy: exact policy and failed grant control.
2. Wrong password (50126): not labelled CA.
3. MFA interrupt: no claim of failed MFA.
4. No CA permission: partial evidence, no policy name.
5. Several matches: selection or explicit multi-event.
6. No events: retention, scope and interactive-only limits shown.
7. Viewer, out-of-scope subject, unknown subject, other-tenant token, another user's case: denied, no detail leaked.
8. Intune not connected: device UNKNOWN, rest works.
9. Change approval: audit record, zero tenant write calls.
10. Report-only failure is not given as the cause.
11. 429 with `Retry-After`: retried, then partial with reason.
12. Logs and audit contain no UPN, IP or payload; export redaction and CSV neutralisation work.
13. No AI client call happens during investigation.

Done when tests pass, an identity SME validates the playbooks, security reviews data handling, and the demo runs on approved test-tenant events. Targets: event list within 5 s and diagnosis within 10 s for a narrow window; measure and report.
