# Policy Advisor: how it works (after Phase 6)

Read-only and recommendation-first. Nothing here writes to a tenant.

## What it answers

| Type | Example | How it is answered | Who |
|---|---|---|---|
| General knowledge | How does Conditional Access work? | Curated guidance library, labelled "Documentation, not your tenant" | Everyone |
| Change draft | Require MFA for all administrators | Catalogue scenario (PA-01..PA-10), engine-built draft, approval workflow | Everyone to draft, Consultant to submit |
| Block a website | Block example.com | PA-11, guided: devices, goal, strictness, then a draft and a checks table (all Unknown) | Everyone to draft, Consultant to submit |
| Readiness | Is my tenant ready to enforce this? | Readiness page checks matched to the plan's prerequisites; unmatched = Unknown | Everyone |
| Investigation | Why could @Alex not sign in to Teams yesterday? | Sign-in logs, deterministic | Consultant, ProductAdmin |
| Tenant query | Which licences are assigned to @Finance? | Graph read, table, CSV | Consultant, ProductAdmin |
| Report | Generate Windows Intune compliance report | Graph read, table, filters, CSV | Consultant, ProductAdmin |

Tenant types are decided on the server before any model call and never get a library answer. A Viewer asking one gets 403.

## Switches and limits
- `Advisor:UserLevelEvidence` (default false): user-level answers, picker lookup and CSV export. Off means a clear "switched off" answer, never "no results".
- `Advisor:ChatPerMinute` (default 20) and the lookup limit (90 a minute).
- Tables show 50 rows, the rest by "Show next 50". Exports last 30 minutes, 5 per user, in memory (use a shared cache before scaling out).
- `AdvisorLlm:Mode=Deterministic` turns the model off entirely.

## Privacy rules in force
Emails, URLs, IPs and GUIDs are replaced by tokens before text reaches the model; picked users, groups and devices too. The audit log keeps hashes and counts, never names. CSV cells that start with `= + - @` are neutralised. Tenant text is shown as plain text.

## Graph permissions (application, read-only)
AuditLog.Read.All, Directory.Read.All, Policy.Read.All (sign-ins); User.Read.All, GroupMember.Read.All, Organization.Read.All (licences); DeviceManagementManagedDevices.Read.All (devices). A refused permission is named in the answer. No live-tenant run happens until the Product Owner approves it in writing.

## Evaluation
- `AdvisorEvalTests` and `Eval/advisor-golden.json`: catalogue matching and safety cases.
- `ReadinessAndEvalTests`: at least four cases per request type, plus ambiguous, off-topic and hostile input that must never produce a plan or a confirmed tenant claim.
- The live model run is opt-in and skipped by default.

## Known gaps
- PA-02 to PA-11 wording is draft pending Microsoft specialist review, including the portal menu names in the Block checks.
- Block prerequisites and readiness matches are not read from the tenant; unmatched items say Unknown.
- Log upload, delegated sign-in and any tenant write are out of scope.
