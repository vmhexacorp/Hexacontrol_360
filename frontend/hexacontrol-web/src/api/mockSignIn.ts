import { ApiError } from './errors'
import type { CaPolicyResult, SignInCase, SignInDiagnosis, DeviceEvidence, FollowUpAnswer, ChangeDraftResult, SignInFinding, SignInCheck, SignInReading, SignInEventRow, SignInEventView, SignInLookup, SignInSearchRequest, SignInState, SignInStatus } from './types'

// Demo data for /investigate/signin when VITE_USE_MOCK=true. Invented people at example.com. It mirrors the server's rules:
// out-of-scope and unknown people look the same, cases belong to the session, and nothing is ever written.

interface Person { id: string; name: string; upn: string; inScope: boolean; events: (day: string) => SignInEventRow[]; hideCa?: boolean; throttleAfter?: number }

const policy = (name: string, result: string, grant: string[] = [], session: string[] = []): CaPolicyResult =>
  ({ name, result, grantControls: grant, sessionControls: session, isReportOnly: result.startsWith('reportOnly') })

function ev(id: string, day: string, hhmm: string, app: string, code: number, reason: string | null, caStatus: string, ca: CaPolicyResult[] | null, extra: Partial<SignInEventRow> = {}): SignInEventRow {
  return {
    id, timeUtc: `${day}T${hhmm}:00Z`, app, client: 'Browser', correlationId: `c0000000-0000-4000-8000-${id.padStart(12, '0')}`, requestId: id,
    outcome: code === 0 ? 'success' : [50058, 50140, 50072, 50079, 50076].includes(code) ? 'interrupted' : 'failure',
    errorCode: code, failureReason: reason, additionalDetails: null, caStatus, caPolicies: ca,
    ip: '203.0.113.9', location: 'Pune, IN', deviceId: 'dev-1', deviceName: 'ALEX-LAPTOP', requirement: 'singleFactorAuthentication', ...extra,
  }
}

const compliant = policy('Require compliant device (example)', 'failure', ['compliantDevice'])
const reportOnly = policy('Report-only: block unknown locations (example)', 'reportOnlyFailure', ['block'])
const mfa = policy('Require MFA for all users (example)', 'success', ['mfa'])

const people: Person[] = [
  { id: 'a1e4c000-0000-4000-8000-000000000001', name: 'Alex Example', upn: 'alex.example@example.com', inScope: true, events: d => [
    ev('1001', d, '04:58', 'Microsoft Teams', 53000, 'Device is not in required device state', 'failure', [compliant, reportOnly], { additionalDetails: 'The device is not compliant.' }),
    ev('1002', d, '05:01', 'Microsoft Teams', 50076, 'Strong Authentication is required.', 'success', [mfa], { requirement: 'multiFactorAuthentication' }),
    ev('1003', d, '05:04', 'Microsoft Teams', 0, null, 'success', [mfa], { requirement: 'multiFactorAuthentication' }),
    ev('1004', d, '05:20', 'Microsoft Outlook', 0, null, 'notApplied', []),
  ] },
  { id: 'a1e4c000-0000-4000-8000-000000000002', name: 'Priya Example', upn: 'priya.example@example.com', inScope: true, events: d => [
    ev('2001', d, '04:55', 'Microsoft Teams', 50126, 'Invalid username or password.', 'notApplied', [], { ip: '203.0.113.20', location: 'Mumbai, IN', deviceId: null, deviceName: null }),
  ] },
  { id: 'a1e4c000-0000-4000-8000-000000000003', name: 'Sam Example', upn: 'sam.example@example.com', inScope: true, events: () => [] },
  { id: 'a1e4c000-0000-4000-8000-000000000006', name: 'Casey Example', upn: 'casey.example@example.com', inScope: true, hideCa: true, events: d => [
    ev('6001', d, '04:58', 'Microsoft Teams', 53003, 'Blocked by Conditional Access.', 'failure', null),
  ] },
  { id: 'a1e4c000-0000-4000-8000-000000000007', name: 'Riley Example', upn: 'riley.example@example.com', inScope: true, throttleAfter: 2, events: d =>
    [0, 1, 2, 3, 4].map(i => ev(`700${i}`, d, `04:${40 + i * 3}`, 'Microsoft Teams', 0, null, 'notApplied', [])) },
  { id: 'a1e4c000-0000-4000-8000-000000000008', name: 'Alexis Example', upn: 'alexis.example@example.com', inScope: true, events: d => [
    ev('8001', d, '04:50', 'Microsoft Teams', 0, null, 'notApplied', []),
  ] },
  { id: 'a1e4c000-0000-4000-8000-000000000005', name: 'Morgan Example', upn: 'morgan.example@example.com', inScope: false, events: d => [
    ev('5001', d, '04:58', 'Microsoft Teams', 53003, 'Blocked by Conditional Access.', 'failure', [compliant]),
  ] },
]

const cases = new Map<string, SignInCase>()
const diagnoses = new Map<string, SignInDiagnosis>()

export function resetSignInMock() { cases.clear(); diagnoses.clear() }

const denied = () => new ApiError(403, { title: 'Not allowed', status: 403, detail: 'You cannot investigate this person.' }, 'Not allowed')
const notFound = () => new ApiError(404, { title: 'Not found', status: 404, detail: 'Case not found.' }, 'Not found')
const bad = (detail: string) => new ApiError(400, { title: 'Invalid request', status: 400, detail }, 'Invalid request')

const FOLLOW_UPS = [
  { key: 'next', title: 'What happened next?' }, { key: 'same-error', title: 'Did the same error happen again?' },
  { key: 'other-apps', title: 'Were other apps affected?' }, { key: 'policies', title: 'Which policies were involved?' },
]
const status: SignInStatus = { enabled: true, roleAllowed: true, defaultHalfWindowMinutes: 30, maxWindowDays: 7, maxEvents: 200, retentionDays: 30, apps: ['teams'], deviceCorrelation: true, followUps: FOLLOW_UPS }

function lookup(body: { query?: string }): SignInLookup {
  const q = (body.query ?? '').trim()
  if (!/^[\p{L}\p{N} .'@_-]{2,64}$/u.test(q)) throw bad('Type 2 to 64 letters, numbers, spaces or . \' @ _ -')
  const users = people.filter(p => p.inScope && (p.name.toLowerCase().startsWith(q.toLowerCase()) || p.upn.startsWith(q.toLowerCase())))
    .map(p => ({ id: p.id, displayName: p.name, userPrincipalName: p.upn, enabled: true }))
  return {
    users, state: 'ok', missingPermissions: [],
    notes: users.length ? [] : ['No matching person among the people you may investigate. A person who does not exist and one outside your assigned scope look the same here.'],
  }
}

function search(r: SignInSearchRequest): SignInCase {
  const p = people.find(x => x.id === r.subjectUserId)
  if (!p || !p.inScope) throw denied()
  if (!/^\d{4}-\d{2}-\d{2}$/.test(r.date ?? '')) throw bad('Choose a date.')
  if (r.time && !/^([01]\d|2[0-3]):[0-5]\d$/.test(r.time)) throw bad('The time must look like 10:30.')
  const half = r.halfWindowMinutes ?? 30
  if (half < 1 || half > 720) throw bad('The time range must be between 1 and 720 minutes either side.')
  const appKey = (r.app ?? '').trim().toLowerCase()
  const match = appKey === 'teams' ? 'teams' : appKey
  let events = p.events(r.date).map(e => (p.hideCa ? { ...e, caPolicies: null } : e))
  const all = events.length
  if (match) events = events.filter(e => e.app.toLowerCase().includes(match))
  if (r.correlationId) events = events.filter(e => e.correlationId === r.correlationId)
  events.sort((a, b) => a.timeUtc.localeCompare(b.timeUtc))

  let state: SignInState = events.length ? 'ok' : 'no-events'
  let evidence: SignInCase['evidenceStatus'] = 'COMPLETE'
  const limitations = [
    'Only interactive sign-ins are included (Microsoft Graph v1.0). Token refreshes and other non-interactive sign-ins are not shown: open the Non-interactive tab of the sign-in logs in the Entra admin center to check them.',
    'Microsoft keeps sign-in records for about 30 days with Entra ID P1 or P2 (confirm for your tenant). Older sign-ins cannot be shown.',
    'Demo data: invented people and sign-ins. Nothing was read from a tenant.',
  ]
  if (match) limitations.push(`${events.length} of ${all} sign-ins in this window match the filter.`)
  if (p.throttleAfter != null && events.length > p.throttleAfter) {
    events = events.slice(0, p.throttleAfter); state = 'throttled'; evidence = 'PARTIAL'
    limitations.push('Microsoft limits how fast sign-in logs can be read. What was read before the limit is shown. Try again in a minute.')
  }
  const noCa = events.filter(e => e.caPolicies === null).length
  if (state !== 'throttled' && noCa > 0) {
    evidence = 'PARTIAL'
    limitations.push(`Microsoft did not return which Conditional Access policies applied for ${noCa} of ${events.length} sign-ins, so no policy is named for them. Reading this may need the Policy.Read.ConditionalAccess or Policy.Read.All permission (not confirmed).`)
  }
  const zone = r.timeZone || 'UTC'
  const when = r.time ? `${r.date} around ${r.time} (±${half} min)` : `${r.date} (whole day)`
  const c: SignInCase = {
    caseId: Array.from({ length: 24 }, () => '0123456789abcdef'[Math.floor(Math.random() * 16)]).join(''),
    tenantId: 'demo', subjectUserId: p.id, subjectDisplayName: p.name,
    windowUtc: { from: `${r.date}T00:00:00Z`, to: `${r.date}T23:59:59Z` }, timeZone: zone, appFilter: r.app || null,
    events, selectedSignInIds: events.length === 1 ? [events[0].id] : [], evidenceStatus: evidence, state,
    findings: [], recommendedChecks: [], limitations, missingPermissions: [], collectedAt: new Date().toISOString(), changeStatus: 'NOT_DEPLOYED',
    interpretedScope: `Searching: ${p.name}, ${when}, ${zone}, ${r.app ? `app ${r.app}` : 'all apps'} (demo)`,
    truncated: false,
  }
  cases.set(c.caseId, c)
  return c
}

function view(id: string, caseId: string): SignInEventView {
  const e = cases.get(caseId)?.events.find(x => x.id === id)
  if (!e) throw notFound()
  return {
    event: e,
    applied: e.caPolicies?.filter(p => !p.isReportOnly) ?? null,
    reportOnly: e.caPolicies?.filter(p => p.isReportOnly) ?? null,
    caDetailsAvailable: e.caPolicies !== null,
    notes: [e.caPolicies === null
      ? 'Microsoft did not return which Conditional Access policies applied to this sign-in, so none is named.'
      : 'These results are what Microsoft recorded at the time of the sign-in. The policies may have been changed since.'],
  }
}


// ---- Phase 2 (mirrors the server's deterministic rules; draft playbook wording from the spec table) ----

const PLAYBOOK: Record<number, { meaning: string; first: string; url: string; validate: string }> = {
  50126: { meaning: 'Wrong user name or password', first: 'Confirm the account typed and whether the password was reset recently', url: 'https://entra.microsoft.com/', validate: 'The person signs in again and the sign-in log shows a success.' },
  53000: { meaning: 'Policy needs a compliant device', first: 'Check device compliance in Intune', url: 'https://intune.microsoft.com/', validate: 'The device shows as compliant, then the person signs in again.' },
  53003: { meaning: 'Blocked by Conditional Access', first: 'Open the sign-in in the Entra sign-in logs and read its Conditional Access tab', url: 'https://entra.microsoft.com/', validate: 'The Conditional Access tab names the policy that blocked it.' },
  50076: { meaning: 'Strong authentication (MFA) was asked for', first: 'Look for the following attempt', url: 'https://entra.microsoft.com/', validate: 'A later sign-in by the same person to the same app succeeded.' },
}
const LOOKUP_URL = 'https://learn.microsoft.com/entra/identity-platform/reference-error-codes'

function diagnose(c: SignInCase, ids: string[]): SignInDiagnosis {
  const sel = c.events.filter(e => ids.includes(e.id)).sort((a, b) => a.timeUtc.localeCompare(b.timeUtc))
  const base = { caseId: c.caseId, limitations: c.limitations, playbookStatus: 'draft-1 (draft-pending-SME)', analysedIds: sel.map(e => e.id) }
  if (c.state !== 'ok' || sel.length === 0) {
    return { ...base, multiEvent: false, certainty: 'UNKNOWN', headline: c.state === 'no-events' || sel.length === 0
      ? `No sign-ins were found for ${c.subjectDisplayName} in this search. That does not show that the person had no problem: non-interactive sign-ins and records older than about 30 days are not covered.`
      : 'The sign-in records could not be read, so nothing can be said about the cause.',
      findings: [{ type: 'no-evidence', certainty: 'UNKNOWN', rank: 1, evidenceIds: [], summary: 'There is no sign-in evidence to explain.' }],
      recommendedChecks: [{ text: 'Check the Non-interactive tab of the sign-in logs', portalUrl: 'https://entra.microsoft.com/', validate: 'Look for failures in the same time window.' }] }
  }
  const findings: SignInFinding[] = []
  const checks: SignInCheck[] = []
  const lead = sel.find(e => e.outcome === 'failure') ?? sel.find(e => e.outcome === 'interrupted') ?? sel[0]
  const pb = PLAYBOOK[lead.errorCode]
  let headline: string
  let certainty: SignInDiagnosis['certainty'] = 'UNKNOWN'
  if (lead.outcome === 'success') {
    certainty = 'CONFIRMED'; headline = `${lead.app} signed in successfully at ${lead.timeUtc.slice(11, 16)} UTC.`
    findings.push({ type: 'success', certainty, rank: 1, evidenceIds: [lead.id], summary: 'Microsoft recorded this sign-in as successful.' })
  } else if (lead.outcome === 'interrupted') {
    certainty = 'CONFIRMED'; headline = `Microsoft asked for more proof (error ${lead.errorCode}). This is a prompt, not a failed sign-in.`
    findings.push({ type: 'Interrupted', certainty, rank: 1, evidenceIds: [lead.id], summary: 'The record shows a prompt for more proof. It does not show that the person failed MFA.' })
  } else if (pb && lead.failureReason) {
    certainty = 'CONFIRMED'
    const failed = lead.caPolicies?.find(p => !p.isReportOnly && p.result === 'failure')
    headline = `${pb.meaning} (error ${lead.errorCode}).` + (failed ? ` The policy that failed was "${failed.name}".` : lead.errorCode >= 53000 ? ' Conditional Access details are unavailable, so no policy is named.' : '')
    findings.push({ type: lead.errorCode >= 53000 ? 'Device (CA)' : 'Credential', certainty, rank: 1, evidenceIds: [lead.id],
      summary: failed ? `${failed.name}: needed ${failed.grantControls.join(', ')}.` : headline })
  } else {
    headline = `Microsoft error code ${lead.errorCode}${lead.failureReason ? `: "${lead.failureReason}"` : ''}. This tool cannot explain the meaning with confidence.`
    findings.push({ type: 'unknown-code', certainty, rank: 1, evidenceIds: [lead.id], summary: 'The code is shown as Microsoft wrote it.' })
  }
  const ro = sel.flatMap(e => (e.caPolicies ?? []).filter(p => p.isReportOnly).map(p => ({ e, p })))
  if (ro.length) findings.push({ type: 'report-only', certainty: 'CONFIRMED', rank: findings.length + 1, evidenceIds: [ro[0].e.id],
    summary: `Report-only results are listed apart and do not explain it: ${ro.map(x => x.p.name).join(', ')}.` })
  const later = lead.outcome !== 'success' && c.events.find(e => e.outcome === 'success' && e.app === lead.app && e.timeUtc > lead.timeUtc)
  if (later) { headline += ` A later sign-in to ${later.app} at ${later.timeUtc.slice(11, 16)} UTC succeeded.`
    findings.push({ type: 'later-success', certainty: 'CONFIRMED', rank: findings.length + 1, evidenceIds: [lead.id, later.id], summary: 'The person did get in afterwards.' }) }
  if (lead.outcome !== 'success') checks.push({ text: pb?.first ?? 'Look up the code', portalUrl: pb?.url ?? LOOKUP_URL, validate: pb?.validate ?? 'Compare the code with Microsoft\'s reference.' })
  if (sel.length > 1) headline = `${sel.length} sign-ins were analysed together (multi-event). Most important: ${headline}`
  return { ...base, multiEvent: sel.length > 1, certainty, headline, findings, recommendedChecks: checks.slice(0, 3) }
}

function interpret(body: { question?: string; timeZone?: string }): SignInReading {
  const q = (body.question ?? '').trim()
  if (q.length < 3 || q.length > 300) throw bad('Type a question of 3 to 300 characters.')
  const person = people.find(p => q.toLowerCase().includes(p.name.toLowerCase()))?.name ?? null
  const day = (n: number) => new Date(Date.now() + n * 864e5).toISOString().slice(0, 10)
  const date = /\byesterday\b/i.test(q) ? day(-1) : /\btoday\b/i.test(q) ? day(0) : /\b\d{4}-\d{2}-\d{2}\b/.exec(q)?.[0] ?? null
  const t = /\b([01]?\d|2[0-3]):([0-5]\d)\b/.exec(q)
  const time = t ? `${t[1].padStart(2, '0')}:${t[2]}` : null
  const app = /\bteams\b/i.test(q) ? 'teams' : null
  const missing = [...(person ? [] : ['person']), ...(date ? [] : ['date'])]
  return { person, date, time, app, timeZone: body.timeZone || 'UTC', missing,
    understood: missing.length ? `I still need: ${missing.join(' and ')}.` : 'I read this as: look at the chosen person and day. Check it, then press Search.' }
}

const esc = (v: string) => v.replace(/[&<>"']/g, ch => `&#${ch.charCodeAt(0)};`)
const csvSafe = (v: string) => { const t = /^[=+\-@\t\r]/.test(v) ? `'${v}` : v; return /[",\r\n]/.test(t) ? `"${t.replace(/"/g, '""')}"` : t }

export function signInDownload(path: string, body: unknown): { blob: Blob; filename: string } {
  const m = /^\/investigations\/signin\/([0-9a-f]{24})\/export$/.exec(path)
  const c = m ? cases.get(m[1]) : undefined
  if (!c) throw notFound()
  const { format, includeLocation } = body as { format: string; includeLocation?: boolean }
  const stamp = new Date().toISOString().slice(0, 10).replace(/-/g, '')
  const name = `signin-case-${c.caseId.slice(0, 8)}-${stamp}`
  const d = diagnoses.get(c.caseId)
  const events = c.events.map(e => includeLocation ? e : { ...e, ip: undefined, location: undefined })
  if (format === 'json') {
    const text = JSON.stringify({ caseId: c.caseId, subject: c.subjectDisplayName, scope: c.interpretedScope, events, diagnosis: d ?? null,
      limitations: [...c.limitations, ...(includeLocation ? [] : ['IP address and location are removed from this export.'])] }, null, 2)
    return { blob: new Blob([text], { type: 'application/json' }), filename: `${name}.json` }
  }
  if (format === 'csv') {
    const cols = ['id', 'timeUtc', 'app', 'outcome', 'errorCode', 'failureReason', ...(includeLocation ? ['ip', 'location'] : [])]
    const rows = c.events.map(e => cols.map(k => csvSafe(String((e as unknown as Record<string, unknown>)[k] ?? ''))).join(','))
    return { blob: new Blob(['\uFEFF' + [cols.join(','), ...rows].join('\r\n') + '\r\n'], { type: 'text/csv;charset=utf-8' }), filename: `${name}.csv` }
  }
  if (format === 'print') {
    const html = `<!doctype html><meta charset="utf-8"><title>Sign-in case</title><h1>Sign-in case ${esc(c.caseId.slice(0, 8))}</h1><p>${esc(c.interpretedScope)}</p>`
      + `<p>${esc(d?.headline ?? 'No diagnosis was run for this case before it was exported.')}</p>`
      + `<ul>${c.events.map(e => `<li>${esc(e.timeUtc)} ${esc(e.app)} ${esc(e.outcome)} ${e.errorCode}${includeLocation ? ` ${esc(e.ip ?? '')} ${esc(e.location ?? '')}` : ''}</li>`).join('')}</ul>`
    return { blob: new Blob([html], { type: 'text/html' }), filename: `${name}.html` }
  }
  throw bad('Choose JSON, CSV or print.')
}


// ---- Phase 3 (mirrors the server's deterministic rules) ----

function caseAndEvent(caseId: string, id?: string) {
  const c = cases.get(caseId)
  if (!c) throw notFound()
  const e = id === undefined ? undefined : c.events.find(x => x.id === id)
  if (id !== undefined && !e) throw notFound()
  return { c, e }
}

function device(id: string, caseId: string): DeviceEvidence {
  const { e } = caseAndEvent(caseId, id)
  const base = { signInId: id, missingPermissions: [] as string[], notes: [] as string[] }
  if (!e!.deviceId) return { ...base, state: 'no-device', certainty: 'UNKNOWN', summary: 'This sign-in did not report a registered device, so there is nothing to look up in Intune.', device: null }
  if (e!.deviceId !== 'dev-1') return { ...base, state: 'not-found', certainty: 'UNKNOWN', summary: 'Intune has no device with this id. It may be unmanaged, or removed since.', device: null }
  return { ...base, state: 'ok', certainty: 'CONFIRMED', summary: 'Intune reports this device as not compliant now.', device: { compliance: 'noncompliant', operatingSystem: 'Windows', osVersion: '10.0.22631', lastSync: null },
    notes: ['Intune shows the state now, which may differ from the state at the time of the sign-in.'] }
}

function followUp(caseId: string, body: { key?: string; signInId?: string | null }): FollowUpAnswer {
  const { c } = caseAndEvent(caseId)
  const meta = FOLLOW_UPS.find(k => k.key === (body.key ?? '').toLowerCase())
  if (!meta) throw bad('Choose one of the listed questions.')
  const sel = body.signInId ? caseAndEvent(caseId, body.signInId).e! : undefined
  const evs = [...c.events].sort((a, b) => a.timeUtc.localeCompare(b.timeUtc))
  const limitations = ['Based only on the sign-ins already read for this case. Nothing new was read from the tenant.', ...(c.appFilter ? [`This search was limited to ${c.appFilter}, so sign-ins to other apps were not read.`] : []), 'Only interactive sign-ins are included.']
  const t = (e: SignInEventRow) => `${e.timeUtc.slice(11, 16)} UTC ${e.app}`
  const done = (answer: string, ids: string[]) => ({ key: meta.key, title: meta.title, answer, evidenceIds: ids, limitations })
  if (evs.length === 0) return done('There are no sign-ins in this case to look through. That does not show that nothing happened.', [])
  if (meta.key === 'next' || meta.key === 'same-error') if (!sel) throw bad('Choose a sign-in first.')
  if (meta.key === 'next') {
    const later = evs.filter(e => e.timeUtc > sel!.timeUtc && e.id !== sel!.id).slice(0, 5)
    return later.length === 0 ? done('No later sign-in was found in this search. That does not show that none happened afterwards.', [sel!.id])
      : done('After this sign-in: ' + later.map(e => `${t(e)}: ${e.outcome === 'success' ? 'succeeded' : e.outcome === 'interrupted' ? `asked for more proof (error ${e.errorCode})` : `failed (error ${e.errorCode})`}`).join('; ') + '.', [sel!.id, ...later.map(e => e.id)])
  }
  if (meta.key === 'same-error') {
    if (sel!.errorCode === 0) return done('This sign-in succeeded, so there is no error to compare.', [sel!.id])
    const same = evs.filter(e => e.errorCode === sel!.errorCode)
    return done(same.length === 1 ? `Error ${sel!.errorCode} appears once in this search.` : `Error ${sel!.errorCode} appears ${same.length} times in this search: ${same.map(t).join('; ')}.`, same.map(e => e.id))
  }
  if (meta.key === 'other-apps') {
    const apps = [...new Set(evs.map(e => e.app))]
    return done(`${apps.length} app${apps.length === 1 ? '' : 's'} in this search. ` + apps.map(a => { const g = evs.filter(e => e.app === a); return `${a}: ${g.filter(e => e.outcome === 'success').length} succeeded, ${g.filter(e => e.outcome === 'failure').length} failed, ${g.filter(e => e.outcome === 'interrupted').length} asked for more proof` }).join('; ') + '.', evs.map(e => e.id))
  }
  const withCa = evs.filter(e => e.caPolicies)
  const names = [...new Set(withCa.flatMap(e => e.caPolicies!).map(p => `"${p.name}" (${p.result})`))]
  const missing = evs.length - withCa.length
  return done((names.length ? `Listed by Microsoft: ${names.join('; ')}. Report-only results never explain a block.` : 'No Conditional Access policy was listed for these sign-ins.') + (missing ? ` Microsoft returned no policy details for ${missing} of ${evs.length} sign-ins, so none is named for them.` : ''), evs.map(e => e.id))
}

function changeDraft(caseId: string, body: { submit?: boolean; note?: string }): ChangeDraftResult {
  const { c } = caseAndEvent(caseId)
  const d = diagnoses.get(caseId)
  if (!d) throw bad('Analyse the sign-in first, then create a draft.')
  const pkg = {
    scenarioId: 'signin-recommendation', name: `Sign-in follow-up: ${d.findings[0]?.type ?? 'review'}`, scopeId: 'signin-case', scope: 'One sign-in case. No person is named.',
    modeId: 'recommendation', mode: 'Recommendation only', conditions: d.findings.map(f => `${f.certainty}: ${f.summary.replace(c.subjectDisplayName, 'the person')}`),
    rollout: [{ stage: 'Review', detail: 'An approver reads the findings and the checks below. Nothing is applied by this request.' }],
    validation: d.recommendedChecks.map(k => k.validate), prerequisites: d.recommendedChecks.map(k => `Check: ${k.text}`), conflicts: [],
    evidence: [`Sign-in case ${c.caseId.slice(0, 8)}, ${c.events.length} sign-ins`], rollback: 'Nothing was changed, so there is nothing to roll back.',
    catalogueVersion: 'draft-1', draftPendingSme: true,
  } as unknown as ChangeDraftResult['package']
  return { package: pkg, submitted: !!body.submit, requestId: body.submit ? `CR-${caseId.slice(0, 8).toUpperCase()}` : null, productionChange: false }
}

/** Returns undefined when the key is not a sign-in investigation route. */
export function signInRoute(method: string, path: string, body: unknown): unknown {
  if (!path.startsWith('/investigations/signin/')) return undefined
  if (method === 'GET' && path === '/investigations/signin/status') return status
  if (method === 'POST' && path === '/investigations/signin/users/lookup') return lookup(body as { query?: string })
  if (method === 'POST' && path === '/investigations/signin/search') return search(body as SignInSearchRequest)
  const dv = /^\/investigations\/signin\/events\/([\w-]+)\/device\?caseId=([0-9a-f]{24})$/.exec(path)
  if (method === 'GET' && dv) return device(dv[1], dv[2])
  const fu = /^\/investigations\/signin\/([0-9a-f]{24})\/followup$/.exec(path)
  if (method === 'POST' && fu) return followUp(fu[1], body as { key?: string; signInId?: string | null })
  const cd = /^\/investigations\/signin\/([0-9a-f]{24})\/change-draft$/.exec(path)
  if (method === 'POST' && cd) return changeDraft(cd[1], body as { submit?: boolean; note?: string })
  if (method === 'POST' && path === '/investigations/signin/interpret') return interpret(body as { question?: string; timeZone?: string })
  if (method === 'POST' && path === '/investigations/signin/analyze') {
    const { caseId, signInIds } = body as { caseId: string; signInIds: string[] }
    const c = cases.get(caseId)
    if (!c) throw notFound()
    if (!signInIds?.length) throw bad('Choose at least one sign-in.')
    if (signInIds.some(i => !c.events.some(e => e.id === i))) throw notFound()
    const d = diagnose(c, signInIds)
    diagnoses.set(caseId, d)
    return d
  }
  const m = /^\/investigations\/signin\/events\/([\w-]+)\?caseId=([0-9a-f]{24})$/.exec(path)
  if (method === 'GET' && m) return view(m[1], m[2])
  throw new ApiError(404, { title: 'Not found', status: 404 }, 'Not found')
}
