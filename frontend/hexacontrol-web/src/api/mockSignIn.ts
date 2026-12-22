import { ApiError } from './errors'
import type { CaPolicyResult, SignInCase, SignInEventRow, SignInEventView, SignInLookup, SignInSearchRequest, SignInState, SignInStatus } from './types'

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

export function resetSignInMock() { cases.clear() }

const denied = () => new ApiError(403, { title: 'Not allowed', status: 403, detail: 'You cannot investigate this person.' }, 'Not allowed')
const notFound = () => new ApiError(404, { title: 'Not found', status: 404, detail: 'Case not found.' }, 'Not found')
const bad = (detail: string) => new ApiError(400, { title: 'Invalid request', status: 400, detail }, 'Invalid request')

const status: SignInStatus = { enabled: true, roleAllowed: true, defaultHalfWindowMinutes: 30, maxWindowDays: 7, maxEvents: 200, retentionDays: 30, apps: ['teams'] }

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

/** Returns undefined when the key is not a sign-in investigation route. */
export function signInRoute(method: string, path: string, body: unknown): unknown {
  if (!path.startsWith('/investigations/signin/')) return undefined
  if (method === 'GET' && path === '/investigations/signin/status') return status
  if (method === 'POST' && path === '/investigations/signin/users/lookup') return lookup(body as { query?: string })
  if (method === 'POST' && path === '/investigations/signin/search') return search(body as SignInSearchRequest)
  const m = /^\/investigations\/signin\/events\/([\w-]+)\?caseId=([0-9a-f]{24})$/.exec(path)
  if (method === 'GET' && m) return view(m[1], m[2])
  throw new ApiError(404, { title: 'Not found', status: 404 }, 'Not found')
}
