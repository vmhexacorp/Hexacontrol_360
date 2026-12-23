# Executive overview redesign: frontend-only spec (2026-12-23)

Target design: `docs/design/executive-target.png`. Page: `frontend/hexacontrol-web/src/pages/Executive.tsx` (route `/`).

## 1. Hard rules

- Change only files under `frontend/hexacontrol-web/`. Nothing under `backend/`: no endpoints, models, seed JSON, connectors or config.
- Use existing API responses only. No new endpoints or request fields.
- `git diff --stat` must show no `backend/` path. If the repo is not under git, make a baseline commit first (no secrets, `data/*.jsonl` or build output).
- Every number in the image is an example. Never hardcode counts, scores, risks or coverage.
- Keep other pages, routes and the existing live/demo banner unchanged. Keep read-only wording.
- If a design element cannot be fed by existing data, stop and report it.

## 2. Layout

```
Header + 7 nav tabs (existing)
Executive overview  [Design preview*]              [Read-only • N of 5 workloads assessed]
Microsoft security posture and decisions
+ RISK BANNER: N critical | N high | Coverage N of 5 | [Review critical risk →] ------------+
+ ASK: Ask HexaControl 360 [ input ........................................ ] [Ask] -------+
+ TOP BUSINESS RISKS (2/3) ----------------------+ + RECOMMENDED NEXT STEPS (1/3) ---------+
| badge | title, fact | business impact | owner  | | This week / Next 30 days              |
| up to 3 rows                                   | | [View improvement plan] [Approvals]   |
+------------------------------------------------+ | Approvals do not deploy changes.      |
Workload coverage | Trend unavailable until a baseline is collected.
[Entra] [Defender] [Intune] [Purview] [Azure]
(selected workload detail opens here, as today)
```
\* Show "Design preview" only in mock mode (`VITE_USE_MOCK=true`).

Removed from this page: score gauge, overall score, focus ranking, "How it works" and any duplicated entry panel. Delete their CSS only if nothing else uses it.

## 3. Data mapping

Sources (all existing): `GET /api/posture`, `GET /api/posture/{workload}` for the five workloads (`useQueries`, same query keys as the detail panel), and the hook the Plan page already uses. First inspect the real response types and finding ids.

| Element | Rule |
|---|---|
| Assessed workload | Has at least one finding whose status is `Healthy`, `Attention` or `Critical` |
| Coverage, header pill | Count of assessed workloads, of 5 |
| Critical count | All findings with status `Critical` in assessed workloads |
| High count | All findings with status `Attention` (display label "High") |
| Banner subtitle | "Findings from {assessed workload names}" |
| Top risks | Critical first, then Attention; then workload order Entra, Defender, Intune, Purview, Azure; then finding order. Show 3. If more, "View all N" links to `/posture` |
| Fact line | `finding.currentState` |
| Business impact | `finding.businessImpact`; missing: "Not yet described" |
| Title, team owner | New frontend file `src/content/riskPresentation.ts`, keyed by finding id or a stable rule you find in the code. Fallback: finding's own title or control name, else workload name; owner "Unassigned" |
| Next steps | Plan data: "Do Now" items under "This week" (max 2), 30-day items under "Next 30 days" (max 2). Empty group: "Nothing scheduled" |
| Workload score | `score` from `/api/posture`, only when assessed and the backend computes it from live data |
| Purview | Its live score is null and the API still returns a seeded value: never show that number. Show "Live, not scored" |
| Not assessed | Grey card, "Not assessed", no score. Still clickable so the reason is visible |

Default owners (confirm with Product Owner): Entra → Identity team, Defender → Security Operations, Intune → Endpoint team, Purview → Data protection team, Azure → Cloud platform team.

Do not assume Purview and Azure are unassessed: they are in the image, but Purview has a live connector and Azure will work once access is granted.

Scores measure different things. Add a caption under each, confirmed from the code: e.g. Entra "MFA registration", Defender "Secure Score", Intune "compliant devices".

## 4. Behaviour

- **Review critical risk:** opens that workload's detail panel, expands the finding, scrolls and moves focus to it. No critical but some high: "Review top risk". No risks: hide the button.
- **Ask:** Enter or button opens `/advisor` with the text, using the same prefill and auto-run mechanism as the Plan page. Pass it in router state, not the URL. If the text asks what to fix first or about priorities, open `/plan` instead (the advisor has no scenario for that). Empty input does nothing.
- **View improvement plan** → `/plan`. **View approvals** → `/approval`.
- **Workload card:** opens the existing detail panel. Do not rewrite it.

## 5. States (never show a false all-clear)

- Loading: skeletons. Never "0 critical" or "0 of 5" while loading. Render each section as its data arrives.
- A workload request fails: "Could not load" on its card, banner says counts are partial, with Retry.
- Nothing assessed: "No live assessment yet" plus a link to `/onboarding`. No counts.
- Assessed with no risks: "No critical or high findings in {names}" (not "secure").
- Sample findings never count toward risks. In mock mode only, add fixtures in `api/mock.ts` that reproduce the image, under the "Design preview" badge.

## 6. Visual style

Reuse tokens in `styles/app.css`; add only what is missing. Approximate values from the image:

| Item | Value |
|---|---|
| Primary blue | #0B63CE |
| Banner background, left accent | #173552, #F2B33D (accent only when risks exist) |
| Critical badge | text #B42318 on #FDE4E4 |
| High badge | text #7A4E00 on #FDEBC0 |
| Live pill | text #1B6B3A on #DCF2E3 |
| Page background, card border | #F5F7FB, #D8DFEA |
| Radius, gap | 10px, 16px |

Content max width 1500px. Use the app's existing icons or simple inline SVG; no copied Microsoft product logos.

## 7. Responsive and accessibility

- Under 1100px: next steps below risks; coverage cards wrap (3, then 2).
- Under 720px (to 320px): banner and ask box stack; each risk row becomes a card with labelled fields.
- One `h1`, `h2` per section; risks as a real table or list with labels; cards are buttons; badges include words; visible focus; contrast 4.5:1; axe clean.

## 8. Tests and definition of done

Update `Executive` tests (the old score assertions will fail by design) and cover: counts match findings; Sample findings excluded; unassessed and Purview cards show no number; loading and failure never show zero; Ask routing; review button opens the right finding.

Done when `vitest run`, `tsc -b` and `npm run build` pass, no `backend/` file changed, and screenshots at 1536px, 1024px and 375px are compared with the target.
