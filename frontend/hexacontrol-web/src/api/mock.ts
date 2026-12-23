// DEV-ONLY stand-in for the .NET API (enabled with VITE_USE_MOCK=true).
// It mirrors the backend contract and holds the spec's seed values so components never hard-code them.
// Replace with the real API: nothing else in the UI imports this file except client.ts.
import { ApiError } from './errors'
import { resetSignInMock, signInDownload, signInRoute } from './mockSignIn'
import type {
  AdvisorRequest, AdvisorResult, ApprovalPackage, ChatRequest, ChatResponse, AuditEvent, Conflict, ConnectorHealth, Decision,
  AdvisorAnswer, AnswerBlock, DirectoryEntity, LookupResponse, RowsResponse, AdvisorSuggestion, DecisionResult, Finding, ImpactPreview, Plan, PlanItem, PolicyDraft, Posture, ReadinessReport,
  ReadinessRow, ScenarioCatalogue, ScenarioInfo, Tenant, Workload, AuditVerification, ChangeDecisionResult, ChangeRequest, ChangeRequestView, SubmitChange,
} from './types'

const posture: Posture = {
  overallScore: 72,
  prioritizedGaps: 23,
  workloads: [
    { workload: 'defender', label: 'Defender', score: 74, improvements: 12, color: '#1267b3', facts: ['3 medium-severity XDR incidents open', '92% endpoint onboarding coverage', '17 devices missing recommended ASR baseline', '2 email protection policy gaps'] },
    { workload: 'entra', label: 'Entra', score: 68, improvements: 8, color: '#2d82c7', facts: ['96% MFA registration; 4 privileged accounts need stronger authentication', '6 Conditional Access policies active; 2 baseline gaps', '11 permanent privileged-role assignments to review', '31 inactive guest accounts over 90 days'] },
    { workload: 'intune', label: 'Intune', score: 81, improvements: 6, color: '#16845b', facts: ['487 devices enrolled; 18 currently non-compliant', '94% BitLocker coverage', '13 Finance devices need Endpoint DLP prerequisite validation', '9 stale devices over 30 days'] },
    { workload: 'purview', label: 'Purview', score: 54, improvements: 16, color: '#7758c8', facts: ['4 sensitivity labels published', '2 DLP policies in audit mode', '86 external-sharing events flagged for review', '27 sample DLP matches involving browser/cloud destinations'] },
    { workload: 'azure', label: 'Azure', score: 76, improvements: 9, color: '#c97a00', facts: ['Defender for Cloud enabled on 2 subscriptions', '3 internet-exposed resources need owner validation', '9 workloads outside backup baseline', '5 Key Vault secrets expire within 45 days'] },
  ],
  priorities: [
    { title: 'Privileged identity protection', detail: 'MFA / PIM / Conditional Access gaps', severity: 'Critical' },
    { title: 'Endpoint DLP readiness', detail: '13 sample devices need prerequisite validation', severity: 'High' },
    { title: 'AI data protection', detail: 'Unsanctioned AI destination controls need review', severity: 'High' },
  ],
}

const conflicts: Conflict[] = [
  { control: 'Finance AI upload protection', observed: 'Purview DLP audit-only', conflict: '13 devices not ready', tone: 'warn', recommendation: 'Pilot ready devices first' },
  { control: 'Privileged access', observed: 'CA + MFA active', conflict: '11 permanent assignments', tone: 'bad', recommendation: 'Introduce PIM workflow' },
  { control: 'Unmanaged SharePoint', observed: 'Browser access allowed', conflict: 'Download unrestricted', tone: 'warn', recommendation: 'Use CA + session controls' },
]

const catalogue: ScenarioCatalogue = {
  scenarios: [
    { scenarioId: 'PA-01', chip: 'Protect data from AI', prompt: 'Protect Finance documents from public AI websites while allowing approved enterprise AI', objective: 'Protect Finance documents from public AI websites while allowing approved enterprise AI' },
    { scenarioId: 'PA-02', chip: 'Secure admins', prompt: 'Secure privileged administrators using phishing-resistant authentication', objective: 'Secure privileged administrators using phishing-resistant authentication', status: 'draft-pending-SME' },
    { scenarioId: 'PA-03', chip: 'Reduce sharing', prompt: 'Reduce external sharing without blocking approved partners', objective: 'Reduce external sharing without blocking approved partners', status: 'draft-pending-SME' },
    { scenarioId: 'PA-11', chip: 'Block a website', prompt: 'Block access to a website or domain on company devices', objective: 'Block access to a website or domain on company devices', status: 'draft-pending-SME', parameter: 'domain' },
  ],
  scopes: [
    { id: 'finance', label: 'Finance users · 126 (sample: set Graph:ScopeGroups:finance)', users: 126, devicesReady: 113, devicesNeedingRemediation: 13 },
    { id: 'pilot', label: 'Pilot group · 25', users: 25 },
    { id: 'all', label: 'All employees · 2,450', users: 2450 },
  ],
  modes: [
    { id: 'audit-warn-block', label: 'Audit → Warn → Block' },
    { id: 'audit-only', label: 'Audit only' },
    { id: 'block-override', label: 'Block with override' },
  ],
}

const keywords: Record<string, string[]> = {
  'PA-01': ['public ai', 'ai website', 'finance documents', 'protect data from ai'],
  'PA-02': ['privileged', 'phishing', 'administrator', 'secure admins'],
  'PA-03': ['external sharing', 'partner', 'reduce sharing'],
}

function resolveScenario(req: AdvisorRequest): ScenarioInfo {
  const byId = catalogue.scenarios.find(s => s.scenarioId === req.scenarioId)
  if (byId) return byId
  const text = (req.prompt ?? '').toLowerCase().trim()
  const hit = catalogue.scenarios.find(
    s => s.prompt.toLowerCase() === text || s.chip.toLowerCase() === text ||
      (keywords[s.scenarioId] ?? []).some(k => text.includes(k)),
  )
  if (!hit) {
    throw new ApiError(422, {
      title: 'Unsupported request',
      status: 422,
      detail: 'The advisor only supports the scenarios below. Choose one of them.',
      supportedScenarios: catalogue.scenarios,
    }, 'Unsupported request')
  }
  return hit
}

/** Mirrors the backend's Deterministic mode: no LLM, the engine answers or refuses. */
// Mirrors AdvisorSuggestions.cs: most specific keywords first, one card per scenario.
const SUGGESTION_MAP: [string, string[]][] = [
  ['PA-04', ['legacy auth', 'legacy authentication', 'basic auth']],
  ['PA-02', ['privileged', 'admin', 'mfa', 'pim', 'role assignment']],
  ['PA-05', ['non-compliant', 'noncompliant', 'compliance', 'device']],
  ['PA-06', ['label', 'sensitivity']],
  ['PA-03', ['sharing', 'guest', 'external']],
  ['PA-01', ['dlp', 'data loss', 'exfiltrat', 'ai data', 'ai app', 'ai destination', 'unsanctioned']],
]
function suggestions(): AdvisorSuggestion[] {
  const used = new Set<string>()
  const out: AdvisorSuggestion[] = []
  const ordered = [...posture.priorities].sort((a, b) => (a.severity === 'Critical' ? 0 : 1) - (b.severity === 'Critical' ? 0 : 1))
  for (const p of ordered) {
    const text = `${p.title} ${p.detail}`.toLowerCase()
    const hit = SUGGESTION_MAP.find(([, keys]) => keys.some(k => text.includes(k)))
    const sc = hit && catalogue.scenarios.find(s => s.scenarioId === hit[0])
    if (!hit || !sc || used.has(hit[0])) continue
    used.add(hit[0])
    out.push({ scenarioId: sc.scenarioId, title: p.title, why: p.detail, prompt: sc.prompt, severity: p.severity })
    if (out.length === 3) break
  }
  return out
}

// Mirrors RequestClassifier on the server: questions that need user-level evidence are decided before any answer is built.
const USER_LEVEL = /\b(why\s+(could|can|was|is|did)\b.*\b(sign|log)\s?-?\s?in|can'?t\s+(sign|log)\s?-?\s?in|which\s+licen[cs]es?|licen[cs]es?\s+(are\s+)?assigned|compliance\s+report|how many\s+(users|devices)|\bwho\b.*\b(missing|without)\b.*\b(licen[cs]e|E[135])\b)/i
const HOWTO = /^\s*(how\s+(do|does|can|to|should|is|are)|what\s+(is|are|does)|explain)\b/i
const MOCK_CAN_SEE_USER_LEVEL = (((import.meta.env.VITE_MOCK_ROLE as string | undefined) ?? 'ProductAdmin') !== 'Viewer')

function answerFor(r: ChatResponse, now: string): AdvisorAnswer {
  if (r.result) {
    return {
      requestType: 'CHANGE_DRAFT', status: 'answered', headline: r.result.objective, confidence: 'likely',
      evidence: [{ workload: 'Catalogue', source: 'Policy catalogue mock-dev (draft until reviewed by a specialist)', collectedAt: now, scope: r.result.scope.label, missingPermissions: [], limits: ['Built from the catalogue and sample summary counts, not from live user-level records.'] }],
      blocks: [{ kind: 'PolicyDraft', title: r.result.objective, policy: r.result }],
      unknowns: ['Nothing has been changed in your tenant. An administrator must approve and apply every change.'],
      nextActions: [{ label: 'Send for approval', kind: 'draft', value: r.result.scenarioId }],
      context: { scenario: r.result.scenarioId },
    }
  }
  return {
    requestType: 'CHANGE_DRAFT', status: 'unsupported', headline: r.message, confidence: 'unknown', evidence: [], blocks: [],
    unknowns: r.notice ? [r.notice] : [],
    nextActions: (r.supportedScenarios ?? []).slice(0, 3).map(s => ({ label: s.chip, kind: 'ask' as const, value: s.prompt })),
    context: {},
  }
}

// Invented people for the demo picker (example.com). The real server searches your directory.
const PEOPLE: DirectoryEntity[] = [
  { type: 'user', id: '11111111-1111-4111-8111-111111111111', label: 'Alex Example', detail: 'alex.example@example.com' },
  { type: 'user', id: '22222222-2222-4222-8222-222222222222', label: 'Priya Example', detail: 'priya.example@example.com' },
  { type: 'group', id: '33333333-3333-4333-8333-333333333333', label: 'Finance Example', detail: null },
  { type: 'group', id: '55555555-5555-4555-8555-555555555555', label: 'Large Example', detail: null },
]
const ALEX = PEOPLE[0].id

function lookup(p: URLSearchParams): LookupResponse {
  const type = p.get('type'), q = (p.get('q') ?? '').toLowerCase()
  if (!/^[\p{L}\p{N} .'@_-]{2,64}$/u.test(p.get('q') ?? '') || !['user', 'group', 'device'].includes(type ?? ''))
    throw new ApiError(400, { title: 'Invalid search', status: 400, detail: "Type 2 to 64 letters, numbers, spaces or . ' @ _ -" }, 'Invalid search')
  return { items: PEOPLE.filter(e => e.type === type && (e.label.toLowerCase().includes(q) || (e.detail ?? '').toLowerCase().includes(q))), missingPermissions: [] }
}

// Mirrors TimeRangeParser on the server (simplified: UTC days).
function mockRange(msg: string, ctx?: { from?: string | null; to?: string | null }) {
  const day = 86_400_000, now = Date.now(), midnight = new Date(new Date(now).toISOString().slice(0, 10) + 'T00:00:00Z').getTime()
  const n = /\b(?:last|past)\s+(\d{1,3})\s+days?\b/i.exec(msg)
  if (/\byesterday\b/i.test(msg)) return { from: midnight - day, to: midnight, label: 'yesterday' }
  if (/\btoday\b/i.test(msg)) return { from: midnight, to: now, label: 'today so far' }
  if (/\b(last|past)\s+week\b/i.test(msg)) return { from: now - 7 * day, to: now, label: 'the last 7 days' }
  if (n) return { from: now - Number(n[1]) * day, to: now, label: `the last ${n[1]} days` }
  if (ctx?.from && ctx?.to) return { from: Date.parse(ctx.from), to: Date.parse(ctx.to), label: 'the same period as before' }
  return null
}

function investigate(req: ChatRequest, now: string): ChatResponse {
  const base = { source: 'deterministic' as const, result: null, notice: null, supportedScenarios: null, catalogueVersion: 'mock-dev' }
  const ctx = req.context ?? {}
  const app = /teams/i.test(req.message) ? 'teams' : (ctx.app ?? null)
  const user = (req.picked ?? []).find(p => p.type === 'user')
  const done = (a: AdvisorAnswer, clarify = false): ChatResponse =>
    ({ ...base, intent: clarify ? 'clarify' : 'answer', message: clarify ? '' : a.headline, clarifyingQuestion: clarify ? a.headline : null, answer: a })
  const ask = (headline: string, why: string, choices: string[] = []): ChatResponse => done({
    requestType: 'INVESTIGATION', status: 'needs_clarification', headline, confidence: 'unknown', evidence: [], blocks: [], unknowns: [why],
    nextActions: choices.map(c => ({ label: c, kind: 'ask' as const, value: c.toLowerCase() })), context: { ...ctx, app },
  }, true)
  if (!user) return ask('Which person is this about? Type @ and choose them from the list.', 'Names typed as plain text are not used, because they cannot be matched to the right account or kept out of the AI service reliably.')
  const range = mockRange(req.message, ctx)
  if (!range) return ask('Which time period should I look at?', 'I need a time range so I look at the right sign-in records.', ['Today', 'Yesterday', 'Last 7 days'])

  const span = range.to - range.from
  const at = (f: number) => new Date(range.from + span * f).toISOString()
  const teams = user.id === ALEX
  const blocked = 'Policy that blocked it: Require compliant device for Microsoft 365 (needs: compliantDevice)'
  const meaning = 'Error code 53000. A Conditional Access policy needs a compliant device and this device is not compliant.'
  const events: { at: string; title: string; detail: string; status: 'ok' | 'bad' }[] = teams ? [
    { at: at(0.35), title: 'Failed to sign in to Microsoft Teams: The device does not meet the required state', detail: `${meaning} ${blocked}`, status: 'bad' },
    { at: at(0.36), title: 'Failed to sign in to Microsoft Teams: The device does not meet the required state', detail: `${meaning} ${blocked}`, status: 'bad' },
    { at: at(0.37), title: 'Failed to sign in to Microsoft Teams Web Client: The device does not meet the required state', detail: `${meaning} ${blocked}`, status: 'bad' },
  ] : []
  const scope = `1 user · ${range.label} · ${app === 'teams' ? 'Teams' : 'all apps'}`
  const limits = ['Sample data: these sign-ins are invented for the demo.', 'Only interactive sign-ins are read (Microsoft Graph v1.0).', 'Microsoft keeps sign-in records for 7 days, or 30 days with Entra ID P1 or P2.']
  const evidence = [{ workload: 'Entra', source: 'Microsoft Entra sign-in logs (read-only)', collectedAt: now, scope, missingPermissions: [], limits }]
  const context = { ...ctx, from: new Date(range.from).toISOString(), to: new Date(range.to).toISOString(), app }
  if (events.length === 0) {
    return done({
      requestType: 'INVESTIGATION', status: 'answered', confidence: 'unknown', evidence, blocks: [],
      headline: `No sign-in attempts were found${app === 'teams' ? ' for Teams' : ''} for the user in ${range.label}.`,
      unknowns: ['Nothing here shows why the person could not sign in. The records may be outside what Microsoft keeps (usually 30 days with Entra ID P1 or P2, 7 days otherwise).', 'Only interactive sign-ins are read. A sign-in from another app, or one that never reached Microsoft, would not appear.'],
      nextActions: [], context,
    })
  }
  const blocks: AnswerBlock[] = [
    { kind: 'Metrics', title: 'Attempts', metrics: [{ label: 'Attempts', value: '3' }, { label: 'Failed', value: '3' }, { label: 'Succeeded', value: '0' }] },
    { kind: 'Timeline', title: 'Sign-in attempts', timeline: events },
    { kind: 'Steps', title: 'Next safe checks (read-only)', items: ['Check whether the device is marked compliant in Intune, and which compliance rule it fails.'] },
  ]
  return done({
    requestType: 'INVESTIGATION', status: 'answered', confidence: 'confirmed', evidence, blocks,
    headline: 'Blocked: a compliant device is required. 3 of 3 attempts failed for Teams.',
    unknowns: ['Whether the device is compliant right now was not checked. This answer only reports what the sign-in record says.'],
    nextActions: [{ label: 'Look at the last 7 days', kind: 'ask', value: 'last 7 days' }], context,
  })
}

// ---- Licence lookup (mirrors LicenceService on the server; invented people) ----
interface MockMember { name: string; upn: string; enabled: boolean; sku: 'E5' | 'E3' | null; off?: boolean }
const FINANCE_ID = '33333333-3333-4333-8333-333333333333', LARGE_ID = '55555555-5555-4555-8555-555555555555'
const FINANCE: MockMember[] = [
  { name: 'Finance User 1 Example', upn: 'finance.user1@example.com', enabled: true, sku: 'E5' },
  { name: 'Finance User 2 Example', upn: 'finance.user2@example.com', enabled: true, sku: 'E5', off: true },
  { name: 'Finance User 3 Example', upn: 'finance.user3@example.com', enabled: true, sku: 'E5' },
  { name: 'Finance User 4 Example', upn: 'finance.user4@example.com', enabled: true, sku: 'E5' },
  { name: 'Finance User 5 Example', upn: 'finance.user5@example.com', enabled: true, sku: 'E3' },
  { name: 'Finance User 6 Example', upn: 'finance.user6@example.com', enabled: true, sku: 'E3' },
  { name: 'Finance Leaver Example', upn: 'finance.leaver@example.com', enabled: false, sku: 'E5' },
  { name: 'Finance New Starter Example', upn: 'finance.starter@example.com', enabled: true, sku: null },
]
const LARGE: MockMember[] = Array.from({ length: 120 }, (_, i) => ({ name: `User ${String(i + 1).padStart(3, '0')} Example`, upn: `user${i + 1}@example.com`, enabled: true, sku: 'E5' as const }))
const SKU_LABEL = { E5: 'Microsoft 365 E5 (SPE_E5)', E3: 'Microsoft 365 E3 (SPE_E3)' }
const mockTables = new Map<string, { title: string; columns: string[]; rows: string[][] }>()
const LIC_COLUMNS = ['Name', 'Sign-in name', 'Account', 'Licences', 'Turned-off parts', 'Note']
const LICENCE_Q = /\blicen[cs]es?\b|\b(missing|without)\b.*\b(E[135])\b/i
const RULE_WORDS = /\b(missing|without|lack(ing)?|not have|should have|must have|requir(e|ed|es)|exceptions?)\b/i

function licence(req: ChatRequest, now: string): ChatResponse {
  const base = { source: 'deterministic' as const, result: null, notice: null, supportedScenarios: null, catalogueVersion: 'mock-dev' }
  const group = (req.picked ?? []).find(p => p.type === 'group'), user = (req.picked ?? []).find(p => p.type === 'user')
  const out = (a: AdvisorAnswer, clarify = false): ChatResponse =>
    ({ ...base, intent: clarify ? 'clarify' : 'answer', message: clarify ? '' : a.headline, clarifyingQuestion: clarify ? a.headline : null, answer: a })
  const ask = (headline: string, why: string, choices: { label: string; value: string }[] = []) => out({
    requestType: 'TENANT_QUERY', status: 'needs_clarification', headline, confidence: 'unknown', evidence: [], blocks: [], unknowns: [why],
    nextActions: choices.map(c => ({ label: c.label, kind: 'ask' as const, value: c.value })), context: {},
  }, true)
  if (!group && !user) return ask('Which group or person is this about? Type @ and choose one from the list.', 'Names typed as plain text are not used, because they cannot be matched to the right group or account or kept out of the AI service reliably.')

  const members: MockMember[] = group ? (group.id === FINANCE_ID ? FINANCE : group.id === LARGE_ID ? LARGE : [])
    : [user!.id === '11111111-1111-4111-8111-111111111111' ? { name: 'Alex Example', upn: 'alex.example@example.com', enabled: true, sku: 'E5' } : { name: 'Priya Example', upn: 'priya.example@example.com', enabled: true, sku: null }]
  const family = /\b(E[135]|F[135]|P[12])\b/i.exec(req.message)?.[1]?.toUpperCase() ?? (RULE_WORDS.test(req.message) ? req.context?.rule ?? null : null)
  if (!family && group && RULE_WORDS.test(req.message) && !/\bexceptions?\b/i.test(req.message)) {
    return ask('Which licence should everyone in this group have?', '"Missing the required licence" needs a rule, and I will not assume one.',
      (['E5', 'E3'] as const).map(k => ({ label: SKU_LABEL[k], value: `Who is missing ${k}?` })))
  }
  const evidence = [{ workload: 'Entra', source: 'Microsoft Graph users and subscribed licences (read-only)', collectedAt: now, scope: group ? '1 group, including nested groups' : '1 person',
    missingPermissions: [], limits: ['Sample data: these licences are invented for the demo.', 'Only user accounts are listed. Devices, contacts and other group members are not.'] }]

  const counts = new Map<string, number>(); let none = 0, disabled = 0, wrong = 0, off = 0
  const rows = members.map(m => {
    const notes: string[] = []
    if (!m.sku) { none++; notes.push('No licence') }
    if (!m.enabled && m.sku) { disabled++; notes.push('Account is disabled but still holds a licence') }
    if (family && m.sku && !SKU_LABEL[m.sku].includes(`_${family}`)) { wrong++; notes.push(`Has a licence but not ${family}`) }
    if (m.sku) counts.set(m.sku, (counts.get(m.sku) ?? 0) + 1)
    if (m.off) off++
    return { cells: [m.name, m.upn, m.enabled ? 'Enabled' : 'Disabled', m.sku ? SKU_LABEL[m.sku] : 'None', m.off ? 'TEAMS1' : '', notes.join('; ')], exception: notes.length > 0 }
  }).sort((a, b) => Number(b.exception) - Number(a.exception) || a.cells[0].localeCompare(b.cells[0]))
  const total = rows.length, licensed = total - none, exceptions = rows.filter(r => r.exception).length
  const all = rows.map(r => r.cells)
  const id = Array.from({ length: 24 }, () => '0123456789abcdef'[Math.floor(Math.random() * 16)]).join('')
  mockTables.set(id, { title: 'Licences', columns: LIC_COLUMNS, rows: all })

  const blocks: AnswerBlock[] = [{ kind: 'Metrics', title: 'Summary', metrics: [
    { label: 'People', value: String(total) }, { label: 'Licensed', value: String(licensed) }, { label: 'No licence', value: String(none) },
    { label: 'Disabled with licence', value: String(disabled) }, ...(family ? [{ label: `Licensed but not ${family}`, value: String(wrong) }] : []),
  ] }]
  if (counts.size) blocks.push({ kind: 'Table', title: 'Licences in use', table: { columns: ['Licence', 'People'], total: counts.size,
    rows: [...counts].sort((a, b) => b[1] - a[1]).map(([k, n]) => [SKU_LABEL[k as 'E5' | 'E3'], String(n)]) } })
  if (off) blocks.push({ kind: 'Table', title: 'Parts of a licence that are turned off', table: { columns: ['Licence', 'Part turned off', 'People'], total: 1, rows: [[SKU_LABEL.E5, 'TEAMS1', String(off)]] } })
  if (total) blocks.push({ kind: 'Table', title: 'People (exceptions first)', table: { columns: LIC_COLUMNS, rows: all.slice(0, 50), total, pageable: true } })
  const unknowns = [
    ...(family ? [] : ['No rule was given for a required licence, so "missing licence" only means no licence at all. Ask "who is missing E5?" to check a specific one.']),
    ...(group ? ['Licences assigned through a group are counted as the person\'s licences. Whether each one is assigned directly or through a group was not checked.'] : []),
  ]
  const headline = !group ? (none ? 'This person has no licence assigned.' : `This person holds 1 licence: ${SKU_LABEL[members[0].sku!]}.`)
    : `${licensed} of ${total} ${total === 1 ? 'person' : 'people'} in this group ${licensed === 1 ? 'has' : 'have'} a licence. ${exceptions} ${exceptions === 1 ? 'needs' : 'need'} a look.`
  return out({ requestType: 'TENANT_QUERY', status: 'answered', headline, confidence: 'confirmed', evidence, blocks, unknowns,
    nextActions: [{ label: 'Download CSV', kind: 'export', value: id }], context: { rule: family }, exportId: id })
}


// ---- Windows compliance report (mirrors DemoDeviceReader / DeviceService on the server) ----
interface MockDevice { name: string; user: string; state: string; os: string; daysAgo: number | null }
const DEVICES: MockDevice[] = [
  ...[1, 2, 3, 4, 5, 6, 7, 8].map(n => ({ name: `LAPTOP-EXAMPLE-${String(n).padStart(2, '0')}`, user: `user${n}@example.com`, state: 'compliant', os: '10.0.26100', daysAgo: n === 7 ? 45 : n })),
  { name: 'LAPTOP-EXAMPLE-09', user: 'user9@example.com', state: 'noncompliant', os: '10.0.19045', daysAgo: 3 },
  { name: 'LAPTOP-EXAMPLE-10', user: 'user10@example.com', state: 'noncompliant', os: '10.0.19044', daysAgo: null },
  { name: 'LAPTOP-EXAMPLE-11', user: 'user11@example.com', state: 'inGracePeriod', os: '10.0.26100', daysAgo: 2 },
  { name: 'LAPTOP-EXAMPLE-12', user: 'user12@example.com', state: 'unknown', os: '10.0.26100', daysAgo: 5 },
]
const FINANCE_DEVICES = new Set(['LAPTOP-EXAMPLE-01', 'LAPTOP-EXAMPLE-02', 'LAPTOP-EXAMPLE-07', 'LAPTOP-EXAMPLE-09', 'LAPTOP-EXAMPLE-11'])
const DEV_COLUMNS = ['Device', 'Primary user', 'Compliance', 'OS version', 'Last sync (UTC)', 'Days since sync']
const DEVICE_Q = /compliance report|windows.*compliance|\bdevices?\b.*\b(compliant|compliance|stale|sync(ed)?)\b|\b(laptops?|pcs?)\b.*\b(compliant|sync(ed)?)\b/i
const DEVICE_FILTER = /^\s*show (only )?(the )?(non-?compliant|stale|all)( devices)?\s*$/i

function devices(req: ChatRequest, now: string): ChatResponse {
  const base = { source: 'deterministic' as const, result: null, notice: null, supportedScenarios: null, catalogueVersion: 'mock-dev' }
  const group = (req.picked ?? []).find(p => p.type === 'group')
  const fm = DEVICE_FILTER.exec(req.message)?.[3]?.toLowerCase()
  const filter = fm ? (fm === 'all' ? '' : fm === 'stale' ? 'stale' : 'noncompliant') : (req.context?.filter ?? '')
  const scoped = group ? (group.id === FINANCE_ID ? DEVICES.filter(d => FINANCE_DEVICES.has(d.name)) : []) : DEVICES
  const isStale = (d: MockDevice) => d.daysAgo === null || d.daysAgo >= 30
  const label = (d: MockDevice) => d.state === 'compliant' ? 'Compliant' : d.state === 'noncompliant' ? 'Not compliant' : `Other: ${d.state}`
  const total = scoped.length, ok = scoped.filter(d => d.state === 'compliant').length, bad = scoped.filter(d => d.state === 'noncompliant').length
  const other = total - ok - bad, stale = scoped.filter(isStale).length
  const evidence = [{ workload: 'Intune', source: 'Microsoft Graph managed devices (read-only)', collectedAt: now,
    scope: group ? 'Windows devices of people in 1 group' : 'All Windows devices managed by Intune', missingPermissions: [],
    limits: ['Sample data: these devices are invented for the demo.', 'Shown on screen and in the CSV only. Nothing is written to Intune.'] }]
  const mk = (a: AdvisorAnswer): ChatResponse => ({ ...base, intent: 'answer', message: a.headline, clarifyingQuestion: null, answer: a })
  const context = { topic: 'devices', filter }
  if (!total) return mk({ requestType: 'REPORT', status: 'answered', headline: 'No Windows devices were found for this scope.', confidence: 'confirmed', evidence, blocks: [], unknowns: [], nextActions: [], context })

  const rank = (d: MockDevice) => d.state === 'noncompliant' ? 0 : isStale(d) ? 1 : d.state !== 'compliant' ? 2 : 3
  const shown = scoped.filter(d => filter === 'noncompliant' ? d.state === 'noncompliant' : filter === 'stale' ? isStale(d) : true)
    .sort((a, b) => rank(a) - rank(b) || a.name.localeCompare(b.name))
  const rows = shown.map(d => [d.name, d.user, label(d), d.os, d.daysAgo === null ? 'Never' : new Date(Date.now() - d.daysAgo * 864e5).toISOString().slice(0, 16).replace('T', ' '), d.daysAgo === null ? '' : String(d.daysAgo)])
  const id = Array.from({ length: 24 }, () => '0123456789abcdef'[Math.floor(Math.random() * 16)]).join('')
  mockTables.set(id, { title: 'Windows compliance', columns: DEV_COLUMNS, rows })

  const states = new Map<string, number>(); scoped.filter(d => d.state !== 'compliant' && d.state !== 'noncompliant').forEach(d => states.set(d.state, (states.get(d.state) ?? 0) + 1))
  const blocks: AnswerBlock[] = [{ kind: 'Metrics', title: 'Summary', metrics: [
    { label: 'Devices', value: String(total) }, { label: 'Compliant', value: String(ok) }, { label: 'Not compliant', value: String(bad) },
    { label: 'Other or unknown', value: String(other) }, { label: 'No sync for 30+ days', value: String(stale) } ] }]
  if (states.size) blocks.push({ kind: 'Table', title: 'Other states (as Intune reports them)', table: { columns: ['State', 'Devices'], total: states.size, rows: [...states].map(([k, n]) => [k, String(n)]) } })
  blocks.push({ kind: 'Table', title: 'Devices', table: { columns: DEV_COLUMNS, rows: rows.slice(0, 50), total: rows.length, pageable: true } })
  const headline = filter ? `Showing only the ${rows.length} ${filter === 'stale' ? 'stale' : 'not compliant'} ${rows.length === 1 ? 'device' : 'devices'} of ${total}.`
    : `${total} Windows devices: ${ok} compliant, ${bad} not compliant, ${other} in other states. ${stale} ${stale === 1 ? 'has' : 'have'} not synced in over 30 days.`
  const actions: AdvisorAnswer['nextActions'] = [{ label: 'Download CSV', kind: 'export', value: id }]
  if (filter !== 'noncompliant') actions.push({ label: 'Show only non-compliant devices', kind: 'ask', value: 'Show only non-compliant devices' })
  if (filter !== 'stale') actions.push({ label: 'Show only stale devices', kind: 'ask', value: 'Show only stale devices' })
  if (filter) actions.push({ label: 'Show all devices', kind: 'ask', value: 'Show all devices' })
  return mk({ requestType: 'REPORT', status: 'answered', headline, confidence: 'confirmed', evidence, blocks,
    unknowns: [...(group ? ['Devices are matched to the group through their primary user. Devices without a primary user are not included.'] : []), 'Compliance is the state Intune last reported. It is not re-checked here.'],
    nextActions: actions, context, exportId: id })
}

const csvCell = (v: string) => { const x = /^[=+\-@\t\r]/.test(v) ? `'${v}` : v; return /[",\n\r]/.test(x) ? `"${x.replace(/"/g, '""')}"` : x }

export function mockDownloadPost(path: string, body: unknown): { blob: Blob; filename: string } {
  return signInDownload(path, body)
}

export function mockDownload(path: string): { blob: Blob; filename: string } {
  const m = /^\/advisor\/answers\/([0-9a-f]{24})\/export/.exec(path)
  const t = m ? mockTables.get(m[1]) : undefined
  if (!t) throw new ApiError(404, { title: 'This table has expired', status: 404, detail: 'Ask the question again, then download.' }, 'This table has expired')
  const text = [t.columns, ...t.rows].map(r => r.map(csvCell).join(',')).join('\r\n') + '\r\n'
  return { blob: new Blob(['\uFEFF' + text], { type: 'text/csv;charset=utf-8' }), filename: `${(t.title).toLowerCase().replace(/ /g, '-')}-${new Date().toISOString().slice(0, 10).replace(/-/g, '')}.csv` }
}


// ---- "Block example.com" (mirrors UrlBlock / DomainName on the server) ----
const PROTECTED = ['microsoftonline.com', 'microsoft.com', 'office.com', 'office365.com', 'microsoft365.com', 'live.com', 'outlook.com', 'windows.net', 'windows.com', 'azure.com', 'azureedge.net', 'sharepoint.com', 'onmicrosoft.com', 'msauth.net', 'msftauth.net', 'msauthimages.net']
const isProtected = (d: string) => PROTECTED.some(p => d === p || d.endsWith('.' + p))
function parseDomain(input?: string | null): { domain: string; hadPath: boolean } | null {
  let s = (input ?? '').trim()
  if (!s || s.length > 2048) return null
  const sch = /^https?:\/\//i.exec(s)
  if (sch) s = s.slice(sch[0].length); else if (s.includes('://')) return null
  const cut = s.search(/[/?#]/)
  let hadPath = false
  if (cut >= 0) { hadPath = cut < s.length - 1 || s[cut] !== '/'; s = s.slice(0, cut) }
  if (s.includes('@')) return null
  const colon = s.indexOf(':')
  if (colon >= 0) { const port = Number(s.slice(colon + 1)); if (!Number.isInteger(port) || port < 1 || port > 65535) return null; s = s.slice(0, colon) }
  s = s.replace(/\.+$/, '').toLowerCase()
  const labels = s.split('.')
  if (s.length > 253 || labels.length < 2 || !labels.every(l => /^(?!-)[a-z0-9-]{1,63}(?<!-)$/.test(l)) || !/^([a-z]{2,63}|xn--[a-z0-9-]{2,59})$/.test(labels[labels.length - 1])) return null
  return { domain: s, hadPath }
}
const DOMAIN_IN_TEXT = /(?<![\w@.-])(?:https?:\/\/)?(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+(?:[a-z]{2,63}|xn--[a-z0-9-]{2,59})(?::\d{1,5})?(?:\/[^\s<>"')\]]*)?/gi
function findDomain(text: string) { for (const m of text.matchAll(DOMAIN_IN_TEXT)) { const p = parseDomain(m[0]); if (p) return p } return null }
const BLOCK_VERB = /\b(block|blocking|deny|ban|prohibit|restrict|prevent|stop)\b/i
const SITE_WORD = /\b(web\s?sites?|domains?|urls?|sites?)\b/i
const UPLOAD_GOAL = /\b(upload\w*|sensitive|dlp|data\s+loss|leak\w*|exfiltrat\w*|documents?|files?|paste|copy)\b/i
const ACCESS_GOAL = /\b(open\w*|access\w*|visit\w*|brows\w*|reach\w*|go(ing)?\s+to)\b/i
const GOAL_ACCESS = 'Stop people opening it', GOAL_UPLOAD = 'Stop sensitive files being uploaded to it'
const URL_CHECKS = (d: string) => [
  ['Defender for Endpoint licence (Plan 1 or 2)', 'Unknown', 'Microsoft 365 admin center > Billing > Licenses: look for Defender for Endpoint, or a Microsoft 365 E5 or Business Premium licence.'],
  ['Microsoft Defender Antivirus in active mode', 'Unknown', 'Microsoft Defender portal > Assets > Devices: open a test device and check the antivirus state.'],
  ['Network protection in block mode', 'Unknown', 'Intune admin center > Endpoint security > Attack surface reduction: the network protection setting should be on (block).'],
  ['SmartScreen for Microsoft Edge', 'Unknown', 'Intune admin center > Devices > Configuration: the Edge policy for Microsoft Defender SmartScreen should be on.'],
  ['Custom network indicators turned on', 'Unknown', 'Microsoft Defender portal > Settings > Endpoints > General > Advanced features: Custom network indicators.'],
  ['Devices onboarded to Defender for Endpoint', 'Unknown', 'Microsoft Defender portal > Assets > Devices: every device in scope should be listed and recently active.'],
  [`An existing indicator for ${d}`, 'Unknown', `Microsoft Defender portal > Settings > Endpoints > Rules > Indicators > URLs/Domains: search for ${d}.`],
]
const isUrlBlock = (req: ChatRequest) => req.context?.topic === 'urlblock' || (BLOCK_VERB.test(req.message) && (!!findDomain(req.message) || SITE_WORD.test(req.message)))

// ---- "Is my tenant ready to enforce this?" (mirrors ReadinessAnswer on the server) ----
const READY_Q = /\b(is|are)\s+(my|our|the)\s+(tenant|environment|organi[sz]ation)\s+ready\b|\bready\s+to\s+(enforce|apply|deploy|turn\s+on|roll\s*out|switch\s+on|block)\b|\breadiness\s+(for|of|to)\b|\bcan\s+we\s+(safely\s+)?(enforce|turn\s+on|apply)\b/i
const STATE_WORD: Record<string, string> = { Ready: 'Ready', Partial: 'Partly ready', Checking: 'Not validated yet' }
function readinessQ(req: ChatRequest, now: string): ChatResponse {
  const base = { source: 'deterministic' as const, notice: null, supportedScenarios: null, catalogueVersion: 'mock-dev' }
  const id = catalogue.scenarios.find(s => req.message.toLowerCase().includes(s.chip.toLowerCase()) || req.message.includes(s.scenarioId))?.scenarioId
    ?? (req.context?.scenario && catalogue.scenarios.some(s => s.scenarioId === req.context!.scenario) ? req.context.scenario : null)
  if (!id) {
    const a: AdvisorAnswer = { requestType: 'TENANT_QUERY', status: 'needs_clarification', headline: 'Ready to enforce which plan?', confidence: 'unknown', evidence: [], blocks: [],
      unknowns: ['Readiness depends on what the plan needs, so I will not answer for a plan I have not been told about.'],
      nextActions: catalogue.scenarios.slice(0, 3).map(s => ({ label: s.chip, kind: 'ask' as const, value: `Is my tenant ready to enforce ${s.chip}?` })), context: { topic: 'readiness' } }
    return { ...base, intent: 'clarify', message: '', result: null, clarifyingQuestion: a.headline, answer: a }
  }
  const sc = catalogue.scenarios.find(s => s.scenarioId === id)!
  const prereqs = [...new Set(analyse({ scenarioId: id, scope: 'finance', mode: 'audit-only', target: 'example.com' }).recommendations.flatMap(r => r.prerequisites))]
  const rows = prereqs.map(p => {
    const hit = readiness().rows.find(r => p.toLowerCase().includes(r.capability.toLowerCase()))
    const state = hit ? STATE_WORD[hit.readiness] ?? 'Unknown' : 'Unknown'
    return [p, state, hit ? `${hit.capability}: ${hit.observedState}` : 'No readiness check covers this yet. Check it by hand.']
  })
  const n = (s: string) => rows.filter(r => r[1] === s).length
  const ready = n('Ready'), partly = n('Partly ready'), nv = n('Not validated yet'), unknown = rows.length - ready - partly - nv
  const headline = rows.length === 0 ? 'This plan lists no prerequisites, so there is nothing to check before it is enforced.'
    : `Of ${rows.length} things this plan needs, ${ready} ${ready === 1 ? 'is' : 'are'} ready, ${partly} partly ready, ${nv} not validated yet and ${unknown} could not be checked.`
  const tenant = readiness().rows.map(r => [r.capability, STATE_WORD[r.readiness] ?? r.readiness, r.observedState, r.action])
  const a: AdvisorAnswer = {
    requestType: 'TENANT_QUERY', status: 'answered', headline, confidence: validated && unknown === 0 ? 'confirmed' : 'likely',
    evidence: [{ workload: 'Readiness', source: 'Readiness page checks (read-only)', collectedAt: now, scope: 'Tenant-wide, not specific to a group', missingPermissions: [], limits: ['Readiness is tenant-wide. It does not say whether a particular group or device is ready.'] }],
    blocks: [
      ...(rows.length ? [{ kind: 'Table' as const, title: 'What this plan needs', table: { columns: ['Needs', 'Status', 'Evidence'], rows, total: rows.length } }] : []),
      { kind: 'Table' as const, title: 'Tenant readiness today', table: { columns: ['Capability', 'Status', 'Observed', 'Next step'], rows: tenant, total: tenant.length } },
    ],
    unknowns: [
      ...(!validated ? ['The readiness checks have not been run yet, so nothing is confirmed ready. Run them on the Readiness page.'] : []),
      ...(unknown > 0 ? [`${unknown} of the needs have no readiness check yet. They are shown as Unknown, not as ready.`] : []),
      ...(sc.status ? ['No readiness percentage is given for this plan: its content is still a draft pending specialist review.', 'The plan itself is a draft pending validation by a Microsoft specialist.'] : []),
    ],
    nextActions: [{ label: 'Show the plan', kind: 'ask', value: sc.prompt }], context: { topic: 'readiness', scenario: id },
  }
  return { ...base, intent: 'answer', message: headline, result: null, clarifyingQuestion: null, answer: a }
}

function urlBlock(req: ChatRequest, now: string): ChatResponse {
  const base = { source: 'deterministic' as const, notice: null, supportedScenarios: null, catalogueVersion: 'mock-dev' }
  let ctx = req.context?.topic === 'urlblock' ? req.context : null
  const found = findDomain(req.message)
  const prevOk = ctx?.domain ? parseDomain(ctx.domain) : null
  const domain = found?.domain ?? prevOk?.domain ?? null
  if (domain && ctx?.domain && ctx.domain !== domain) ctx = null
  let scopeId = ctx?.scopeId && catalogue.scopes.some(s => s.id === ctx!.scopeId) ? ctx.scopeId : null
  let modeId = ctx?.modeId && catalogue.modes.some(m => m.id === ctx!.modeId) ? ctx.modeId : null
  let goal = ctx?.goal === 'access' || ctx?.goal === 'upload' ? ctx.goal : null
  const ps = catalogue.scopes.filter(s => req.message.toLowerCase().includes(s.label.toLowerCase())).sort((a, b) => b.label.length - a.label.length)[0]
  if (ps) scopeId = ps.id
  const pm = catalogue.modes.filter(m => req.message.toLowerCase().includes(m.label.toLowerCase())).sort((a, b) => b.label.length - a.label.length)[0]
  if (pm) modeId = pm.id
  const noDomain = req.message.replace(/\S*\.\S*/g, ' ')
  if (UPLOAD_GOAL.test(noDomain)) goal = 'upload'; else if (ACCESS_GOAL.test(noDomain)) goal = 'access'
  const context = () => ({ topic: 'urlblock', domain, goal, scopeId, modeId, scenario: 'PA-11' })
  const mk = (a: AdvisorAnswer, kind: 'clarify' | 'answer' | 'recommend' = 'answer', result: AdvisorResult | null = null): ChatResponse =>
    ({ ...base, intent: kind, message: kind === 'clarify' ? '' : a.headline, result, clarifyingQuestion: kind === 'clarify' ? a.headline : null, answer: a })
  const ask = (headline: string, why: string, choices: string[]) => mk({ requestType: 'CHANGE_DRAFT', status: 'needs_clarification', headline, confidence: 'unknown', evidence: [], blocks: [], unknowns: [why],
    nextActions: choices.slice(0, 3).map(c => ({ label: c, kind: 'ask' as const, value: c })), context: context() }, 'clarify')

  if (!domain) return ask('Which website or domain do you want to block? For example example.com.', 'A draft needs one exact website. Names without a domain (like "social media") cannot be turned into a block.', [])
  if (isProtected(domain)) return mk({ requestType: 'CHANGE_DRAFT', status: 'unsupported', confidence: 'unknown', evidence: [], blocks: [], nextActions: [{ label: 'Ask how to block a website', kind: 'ask', value: 'Block a website' }], context: context(),
    headline: `I won't draft a block for ${domain}: it is a core Microsoft service, and blocking it can stop sign-in or Microsoft 365 for everyone.`,
    unknowns: ['Blocking a Microsoft service domain on company devices is almost never what is wanted. If you need to limit one app or one tenant, ask how to do that instead.', 'This list of protected domains is not complete, so review any block with a Microsoft specialist.'] })
  if (goal === 'upload') return mk({ requestType: 'CHANGE_DRAFT', status: 'answered', confidence: 'unknown', evidence: [], blocks: [], context: { ...context(), goal: 'access' },
    headline: `Stopping sensitive files from being uploaded to ${domain} is a data-protection job (Microsoft Purview), not a website block. I have not drafted a block.`,
    unknowns: ['A website block would stop all use of the site, not only uploads of sensitive data. The data-protection route can allow the site and still stop sensitive files going to it.'],
    nextActions: [{ label: 'Protect data from public AI websites', kind: 'ask', value: 'Protect Finance documents from public AI websites while allowing approved enterprise AI' }, { label: `Block ${domain} entirely instead`, kind: 'ask', value: `Stop people opening ${domain}` }] })
  if (!scopeId) return ask(`Which devices should the block of ${domain} cover?`, 'Only devices onboarded to Defender for Endpoint can be covered. Devices that are not managed are not.', catalogue.scopes.map(s => s.label))
  if (!goal) return ask(`What do you want to achieve for ${domain}?`, 'A block and a data-protection control are different things, so the goal decides which one to draft.', [GOAL_ACCESS, GOAL_UPLOAD])
  if (!modeId) return ask(`How strict should the block of ${domain} be to start with?`, 'Starting with audit lets you see who visits the site before anyone is stopped.', catalogue.modes.map(m => m.label))

  const result = analyse({ scenarioId: 'PA-11', scope: scopeId, mode: modeId, target: domain })
  const checks = URL_CHECKS(domain)
  return mk({
    requestType: 'CHANGE_DRAFT', status: 'answered', headline: result.objective, confidence: 'likely',
    evidence: [{ workload: 'Catalogue', source: 'Policy catalogue mock-dev (draft until reviewed by a specialist)', collectedAt: now, scope: result.scope.label, missingPermissions: [], limits: ['Built from the catalogue and sample summary counts, not from live user-level records.'] }],
    blocks: [{ kind: 'PolicyDraft', title: result.objective, policy: result }, { kind: 'Table', title: 'Before anyone applies this: checks', table: { columns: ['Check', 'Status', 'How to check it by hand'], rows: checks, total: checks.length } }],
    unknowns: [
      ...(found?.hadPath ? ['You gave a full address. Only the domain is blocked, because outside Microsoft Edge a single page cannot be blocked.'] : []),
      'Nothing has been changed in your tenant. An administrator must approve and apply every change.',
      'None of the checks below were run. This version does not read these settings, so each one is unknown until someone checks it by hand.',
      'The draft is pending validation by a Microsoft specialist. Menu names in the checks can differ slightly between portal versions.',
    ],
    nextActions: [{ label: 'Send for approval', kind: 'draft', value: 'PA-11' }], context: { ...context(), scenario: 'PA-11' },
  }, 'recommend', result)
}

function chat(req: ChatRequest): ChatResponse {
  const now = new Date().toISOString()
  if (READY_Q.test(req.message) && !HOWTO.test(req.message)) return readinessQ(req, now)
  if (isUrlBlock(req) && !HOWTO.test(req.message) && !USER_LEVEL.test(req.message)) return urlBlock(req, now)
  const licFollow = req.previousType === 'TENANT_QUERY' && (req.picked ?? []).length > 0 && RULE_WORDS.test(req.message) && /\b(E[135]|F[135]|P[12])\b/i.test(req.message)
  const devFollow = req.context?.topic === 'devices' && DEVICE_FILTER.test(req.message)
  const followUp = licFollow || devFollow || req.previousType === 'INVESTIGATION' && /^\s*(and|what about|how about|try)?\s*(the\s+)?(today|yesterday|this week|(last|past)\s+(week|\d{1,3}\s+days?))\s*\??\s*$/i.test(req.message)
  if (followUp || (USER_LEVEL.test(req.message) && !HOWTO.test(req.message))) {
    if (!MOCK_CAN_SEE_USER_LEVEL) throw new ApiError(403, { title: 'Not allowed for your role', status: 403, detail: 'Questions about specific users, devices or sign-ins need the Consultant or Product Admin role.' }, 'Not allowed for your role')
    if (devFollow || DEVICE_Q.test(req.message)) return devices(req, now)
    const type = licFollow ? 'TENANT_QUERY' : /report/i.test(req.message) ? 'REPORT' : followUp || /\b(sign|log)\s?-?\s?in\b/i.test(req.message) ? 'INVESTIGATION' : 'TENANT_QUERY'
    if (type === 'INVESTIGATION') return investigate(req, now)
    if ((type === 'TENANT_QUERY' || type === 'REPORT') && (LICENCE_Q.test(req.message) || ((req.picked ?? []).length > 0 && req.previousType === 'TENANT_QUERY' && RULE_WORDS.test(req.message)))) return licence(req, now)
    const why = 'Reading user-level records for this kind of question is not available in this version yet. It is being added step by step.'
    const answer: AdvisorAnswer = {
      requestType: type, status: 'unsupported', headline: "I can't answer this from your tenant yet, so I won't guess.", confidence: 'unknown',
      evidence: [{ workload: 'Tenant', source: 'No records were read', collectedAt: now, scope: 'None', missingPermissions: [], limits: [why] }],
      blocks: [], unknowns: [why, 'A general answer from documentation would not tell you what is true in your tenant, so none is given.'],
      nextActions: [{ label: 'Ask how a policy works', kind: 'ask', value: 'How does Conditional Access work?' }, { label: 'Draft a policy change', kind: 'ask', value: 'Require MFA for all administrators' }],
      context: {},
    }
    return { source: 'deterministic', intent: 'out_of_scope', message: answer.headline, result: null, clarifyingQuestion: null, notice: null, supportedScenarios: null, catalogueVersion: 'mock-dev', answer }
  }
  try {
    const r = analyse({ prompt: req.message, scope: req.scope, mode: req.mode })
    const resp: ChatResponse = { source: 'deterministic', intent: 'recommend', message: r.objective, result: r, clarifyingQuestion: null, notice: null, supportedScenarios: null, catalogueVersion: 'mock-dev' }
    return { ...resp, answer: answerFor(resp, now) }
  } catch (e) {
    if (e instanceof ApiError && e.status === 422) {
      const resp: ChatResponse = { source: 'deterministic', intent: 'out_of_scope', message: e.message, result: null, clarifyingQuestion: null, notice: 'Outside the supported catalogue. Choose one of the supported scenarios.', supportedScenarios: catalogue.scenarios, catalogueVersion: 'mock-dev' }
      return { ...resp, answer: answerFor(resp, now) }
    }
    throw e
  }
}

function rolloutFor(modeId: string) {
  const audit = { stage: 'Audit', detail: 'Report-only; collect matches without user impact.' }
  const validate = { stage: 'Validate false positives', detail: 'Review matches with the policy owner.' }
  if (modeId === 'audit-only') return [audit, validate]
  if (modeId === 'block-override') return [audit, validate, { stage: 'Block with override', detail: 'Only after administrator approval.' }]
  return [audit, validate, { stage: 'Warn', detail: 'User notification while tuning false positives.' }, { stage: 'Approved blocking', detail: 'Only after administrator approval.' }]
}

function analyse(req: AdvisorRequest): AdvisorResult {
  const sc = resolveScenario(req)
  const scope = catalogue.scopes.find(s => s.id === req.scope) ?? catalogue.scopes[0]
  const mode = catalogue.modes.find(m => m.id === req.mode) ?? catalogue.modes[0]
  const base = {
    scenarioId: sc.scenarioId,
    objective: sc.objective,
    scope,
    enforcementMode: mode,
    rollout: rolloutFor(mode.id),
    adminReviewRequired: true as const,
    mode: 'recommendation-only' as const,
    status: sc.status,
    generatedAt: new Date().toISOString(),
    assumptions: [
      'Synthetic sample data; no customer tenant is connected.',
      'Recommendation only: nothing is deployed or changed in any tenant.',
      ...(sc.status ? ['Scenario content is a draft pending Microsoft SME validation.'] : []),
    ],
    sources: [{ controlId: `${sc.scenarioId}-mock`, catalogueVersion: 'mock-dev' }],
  }

  if (sc.scenarioId === 'PA-11') {
    const parsed = parseDomain(req.target)
    if (!parsed || isProtected(parsed.domain)) throw new ApiError(400, { title: 'Say which website or domain this is about, for example example.com.', status: 400 }, 'Say which website or domain this is about, for example example.com.')
    const d = parsed.domain
    return {
      ...base,
      target: d,
      objective: `Block access to ${d} on company devices`,
      recommendations: [
        { workload: 'Defender', action: `Create a custom network indicator for the domain ${d} in Microsoft Defender, starting with the Audit action. The indicator applies to the domain and its subdomains. Move to Warn, then Block, only after the audit results are reviewed.`, prerequisites: ['Defender for Endpoint Plan 1 or Plan 2 licence'] },
        { workload: 'Defender', action: 'Turn on network protection in block mode so the indicator also applies in browsers other than Microsoft Edge. Keep SmartScreen on for Edge.', prerequisites: ['Microsoft Defender Antivirus in active mode on the devices'] },
        { workload: 'Defender', action: 'Confirm the devices in scope are onboarded to Defender for Endpoint and that Custom network indicators is turned on in the Defender advanced features.', prerequisites: ['Devices in scope onboarded to Defender for Endpoint'] },
      ],
      readiness: { score: null, prerequisites: 3, conflicts: 3 },
      conflicts: [
        'Outside Microsoft Edge, only the whole domain can be blocked. A single page (a full URL path over HTTPS) cannot be blocked in other browsers.',
        'Changes can take a while to reach devices, so test results may lag.',
        'Devices that are not onboarded or not managed are not covered.',
      ],
      validationTests: [
        `On an onboarded test device, open ${d} in Edge and in a second browser. In audit mode both should load and the visit should be recorded.`,
        'After moving to warn or block, confirm the warning or block page appears and the event is visible in Defender.',
        'Confirm an unrelated website still opens normally.',
      ],
    }
  }
  if (sc.scenarioId === 'PA-01') {
    return {
      ...base,
      recommendations: [
        { workload: 'Purview', action: 'Use Confidential + Financial information types. Extend Endpoint DLP from audit to a controlled Finance pilot.', prerequisites: ['Validate Endpoint DLP device onboarding'] },
        { workload: 'Entra + Intune', action: `Scope Finance users and require managed-device context. ${scope.devicesReady != null ? `${scope.devicesReady} sample devices ready; remediate ${scope.devicesNeedingRemediation} first.` : 'Device readiness for this scope is not measured yet.'}`, prerequisites: ['Check Conditional Access exclusions and report-only'] },
        { workload: 'Defender for Cloud Apps', action: 'Maintain approved/unsanctioned AI app catalogue and monitor risky cloud destinations.', prerequisites: ['Remediate remaining Defender endpoint onboarding'] },
      ],
      readiness: { score: 82, prerequisites: 3, conflicts: 1 },
      conflicts: ['Endpoint DLP audit-only vs requested warn/block'],
      validationTests: ['Upload test', 'Policy match', 'User notification', 'Evidence capture'],
    }
  }
  if (sc.scenarioId === 'PA-02') {
    return {
      ...base,
      recommendations: [
        { workload: 'Entra', action: 'Authentication-strength Conditional Access requiring phishing-resistant MFA for directory roles. Register FIDO2 / Windows Hello / certificate methods for the 4 privileged accounts with gaps. Convert the 11 permanent role assignments to PIM-eligible. Exclude monitored break-glass accounts.', prerequisites: ['Entra ID P2 for PIM'] },
        { workload: 'Intune', action: 'Require a compliant device for admin portals.', prerequisites: [] },
        { workload: 'Defender', action: 'Identity and sign-in alerts on privileged activation.', prerequisites: [] },
      ],
      readiness: { score: null, prerequisites: 1, conflicts: 1 },
      conflicts: ['11 permanent privileged-role assignments vs PIM-required activation'],
      validationTests: ['Pending SME validation'],
    }
  }
  return {
    ...base,
    recommendations: [
      { workload: 'Entra', action: 'Partner domain allow-list and cross-tenant access settings for approved partners. Access review for the 31 inactive guests.', prerequisites: [] },
      { workload: 'Purview', action: 'Confidential label restricting external sharing. DLP for sensitive content shared externally (86 flagged events as baseline).', prerequisites: [] },
      { workload: 'SharePoint / Conditional Access', action: 'Session controls for unmanaged devices.', prerequisites: [] },
    ],
    readiness: { score: null, prerequisites: 0, conflicts: 1 },
    conflicts: ['Browser access allowed while download is unrestricted on unmanaged SharePoint'],
    validationTests: ['Pending SME validation'],
  }
}

function draft(req: AdvisorRequest): PolicyDraft {
  const r = analyse(req)
  return {
    label: 'DRAFT, NOT DEPLOYED',
    name: r.scenarioId === 'PA-01' ? 'Finance – Public AI Data Protection' : r.target ? `Block ${r.target}` : r.objective,
    scope: r.target ? `${r.scope.label} + devices onboarded to Defender for Endpoint` : `${r.scope.label} + managed devices`,
    enforcementMode: r.enforcementMode.label,
    conditions: r.recommendations.map(x => `${x.workload}: ${x.action}`),
    validation: r.validationTests,
    status: r.status,
  }
}

function impact(req: AdvisorRequest): ImpactPreview {
  const r = analyse(req)
  const known = r.scope.devicesReady != null
  return {
    usersInScope: r.scope.users,
    devicesReady: r.scope.devicesReady ?? null,
    devicesNeedingRemediation: r.scope.devicesNeedingRemediation ?? null,
    conflicts: r.readiness.conflicts,
    placeholder: !known,
    note: known ? undefined : 'Device split for this scope is a placeholder pending the Product Owner.',
  }
}

// ---- session state (mirrors "persist in server memory per session") ----
const readinessSeed: ReadinessRow[] = [
  { capability: 'Endpoint DLP', observedState: 'Purview policies present', readiness: 'Checking', action: 'Validate device onboarding' },
  { capability: 'Conditional Access', observedState: '6 policies active', readiness: 'Checking', action: 'Check exclusions and report-only' },
  { capability: 'Defender endpoint signal', observedState: '92% onboarded', readiness: 'Checking', action: 'Remediate remaining devices' },
  { capability: 'Cloud app governance', observedState: 'App discovery available', readiness: 'Checking', action: 'Review unsanctioned AI catalogue' },
]
let validated = false
let planGenerated = false
let connected = false
const audit: AuditEvent[] = []
const changes: ChangeRequest[] = []

const planItems: PlanItem[] = [
  { priority: 1, title: 'Disable legacy authentication', risk: 'Critical', tone: 'bad', effort: '1–2 days', status: 'Ready', bucket: 'Do Now' },
  { priority: 2, title: 'Phishing-resistant MFA for privileged roles', risk: 'High', tone: 'bad', effort: '3–5 days', status: 'Ready', bucket: 'Do Now' },
  { priority: 3, title: 'Finance AI data protection pilot', risk: 'High', tone: 'bad', effort: '1–2 weeks', status: 'Prerequisites', bucket: '30 days' },
  { priority: 4, title: 'Restrict unmanaged downloads', risk: 'High', tone: 'warn', effort: '5–7 days', status: 'Design', bucket: '60 days' },
]

const connectorNames = ['Microsoft Graph / Entra', 'Intune', 'Defender', 'Purview', 'Azure Resource Graph']

function readiness(): ReadinessReport {
  return {
    validated,
    rows: readinessSeed.map((r, i) => ({ ...r, readiness: validated ? (i === 2 ? 'Partial' : 'Ready') : 'Checking' })),
    counters: { readyPercent: 82, prerequisiteGaps: 3, conflicts: 1 },
  }
}

// A few fully authored findings so the drill-down layout can be demoed without a backend.
const mockDetail: Record<string, Partial<Finding>> = {
  'entra-1': {
    status: 'Critical',
    recommendedState: '100% of users registered for MFA; privileged roles use phishing-resistant methods.',
    affectedScope: '4 privileged accounts need stronger authentication.',
    businessImpact: 'Privileged accounts without strong MFA are the most common path to tenant takeover.',
    nextAction: 'Register FIDO2 or Windows Hello for the privileged accounts, then enforce with Conditional Access.',
    detail: {
      metrics: [{ label: 'MFA registered', value: '96%', tone: 'ok' }, { label: 'Privileged without strong MFA', value: '4', tone: 'bad' }],
      breakdowns: [{ title: 'Registered methods', items: [
        { label: 'Microsoft Authenticator Push', count: 188 }, { label: 'Mobile Phone', count: 74 }, { label: 'Fido2 Security Key', count: 9, tone: 'ok' },
      ] }],
    },
  },
  'defender-1': {
    status: 'Attention',
    recommendedState: 'No high-severity incident open longer than a day.',
    affectedScope: '3 open incidents, none high severity.',
    nextAction: 'Assign owners and classify the open incidents.',
    businessImpact: 'Unreviewed incidents can mean an attack is already under way.',
    detail: {
      metrics: [{ label: 'Open incidents', value: '3' }, { label: 'High severity', value: '0', tone: 'ok' }],
      breakdowns: [{ title: 'Severity', items: [{ label: 'Medium', count: 3, tone: 'warn' }] }],
      tables: [{ title: 'Top improvement actions', columns: ['Action', 'Points', 'Effort'], rows: [['Turn on ASR rules in block mode', '+12', 'Moderate'], ['Require MFA for admins', '+10', 'Low']] }],
    },
  },
}

// Design preview (mock mode only): Entra, Defender and Intune count as assessed, Purview and Azure stay Sample, so the
// Executive page can be shown the way the target design reads. Nothing here reaches a real tenant.
const mockAssessed: Workload[] = ['entra', 'defender', 'intune']
// Same sentence shape the live collector writes for the Secure Score finding, so the card's evidence line reads correctly.
mockDetail['defender-2'] = { status: 'Info', currentState: 'Microsoft Secure Score 74 of 100' }
mockDetail['intune-1'] = {
  status: 'Attention',
  recommendedState: 'Every enrolled device meets the compliance policy.',
  affectedScope: 'Devices currently reported non-compliant by Intune.',
  businessImpact: 'Devices that do not meet your rules may be able to reach company data.',
  nextAction: 'Review the non-compliant devices and agree who fixes them.',
}

function findings(w: Workload): Finding[] {
  const wl = posture.workloads.find(x => x.workload === w)
  if (!wl) throw new ApiError(404, { title: 'Unknown workload', status: 404 }, 'Unknown workload')
  return wl.facts.map((f, i) => ({
    findingId: `${w}-${i + 1}`, controlId: `${w.toUpperCase()}-MOCK-${i + 1}`, currentState: f,
    status: mockAssessed.includes(w) ? ('Info' as const) : ('Sample' as const), source: 'Sample data (mock mode)',
    ...mockDetail[`${w}-${i + 1}`],
  }))
}

const pkg: ApprovalPackage = {
  packageId: 'PKG-FIN-AI-01',
  name: 'Finance – Public AI Data Protection',
  scope: '25-user pilot',
  mode: 'report-only',
  duration: '7 days',
  evidence: ['27 sample DLP events', '13 devices require remediation', '1 conflict detected'],
  rollback: 'Return policy to audit-only and revoke pilot assignment.',
}

function connectors(): ConnectorHealth[] {
  return connectorNames.map(c => ({
    connector: c,
    state: connected ? 'Healthy' : 'Not connected',
    lastCollection: connected ? new Date().toISOString() : null,
  }))
}

export function resetMock() {
  resetSignInMock()
  validated = false; planGenerated = false; connected = false; audit.length = 0; changes.length = 0
}

export async function mockRequest<T>(method: string, path: string, body?: unknown): Promise<T> {
  const out = route(method, path, body)
  return structuredClone(out) as T
}

function route(method: string, path: string, body: unknown): unknown {
  const key = `${method} ${path}`
  const si = signInRoute(method, path, body)
  if (si !== undefined) return si
  const cm = /^POST \/changes\/([\w-]+)\/(decision|withdraw)$/.exec(key)
  if (cm) return cm[2] === 'decision' ? decideChange(cm[1], body as { decision: string; comment?: string }) : withdrawChange(cm[1])
  const rw = /^GET \/advisor\/answers\/([0-9a-f]{24})\/rows\?offset=(\d+)$/.exec(key)
  if (rw) {
    const t = mockTables.get(rw[1])
    if (!t) throw new ApiError(404, { title: 'This table has expired', status: 404, detail: 'Ask the question again to see the rows.' }, 'This table has expired')
    return { rows: t.rows.slice(Number(rw[2]), Number(rw[2]) + 50), total: t.rows.length, offset: Number(rw[2]) } satisfies RowsResponse
  }
  const lk = /^GET \/advisor\/lookup\?(.*)$/.exec(key)
  if (lk) return lookup(new URLSearchParams(lk[1]))
  const m = /^GET \/posture\/(defender|entra|intune|purview|azure)$/.exec(key)
  if (m) return findings(m[1] as Workload)
  switch (key) {
    case 'GET /tenant': return { tenantName: 'HexaCorp (synthetic)', syntheticData: true } satisfies Tenant
    case 'GET /posture': return posture
    case 'GET /posture/conflicts': return conflicts
    case 'GET /scenarios': return catalogue
    case 'GET /advisor/suggestions': return suggestions()
    case 'POST /advisor/analyse': return analyse(body as AdvisorRequest)
    case 'POST /advisor/chat': return chat(body as ChatRequest)
    case 'POST /advisor/policy-draft': return draft(body as AdvisorRequest)
    case 'POST /advisor/impact-preview': return impact(body as AdvisorRequest)
    case 'GET /readiness': return readiness()
    case 'POST /readiness/validate': validated = true; return readiness()
    case 'GET /plan': return { items: planItems, timeline: planGenerated ? weeks() : null } satisfies Plan
    case 'POST /plan/generate': planGenerated = true; return { items: planItems, timeline: weeks() } satisfies Plan
    case 'GET /approvals/package': return pkg
    case 'POST /approvals/decision': return decide(body as { packageId: string; decision: Decision; comment?: string })
    case 'GET /audit': return [...audit].reverse()
    case 'GET /audit/verify': return { ok: true, checked: audit.length, brokenAtIndex: null, note: 'Sample data: chain check runs on the real backend.' } satisfies AuditVerification
    case 'GET /changes': return changes.map(view).reverse()
    case 'POST /changes': return submitChange(body as SubmitChange)
    case 'GET /connectors': return connectors()
    case 'POST /connectors/simulate-connection': connected = true; return connectors()
    default: throw new ApiError(404, { title: 'Not found', status: 404 }, 'Not found')
  }
}

function weeks() {
  return [
    { week: 1, name: 'Validate', detail: 'Baseline, licensing, exclusions, dependencies.' },
    { week: 2, name: 'Pilot', detail: '25 users, report-only, incident monitoring.' },
    { week: 3, name: 'Warn', detail: 'User notifications, tune false positives.' },
    { week: 4, name: 'Enforce', detail: 'Admin-approved rollout and evidence capture.' },
  ]
}

function decide(b: { packageId: string; decision: Decision; comment?: string }): DecisionResult {
  const outcome = b.decision === 'approve'
    ? 'Pilot approved in demo. No production change performed.'
    : 'Change request recorded: reduce pilot scope and extend report-only period.'
  const auditEvent: AuditEvent = {
    id: crypto.randomUUID(),
    utc: new Date().toISOString(),
    userDisplayName: 'Demo user',
    packageId: b.packageId,
    decision: b.decision,
    comment: b.comment ?? '',
    outcome,
  }
  audit.push(auditEvent)
  return { outcome, productionChange: false, auditEvent }
}

// ---- change requests (mock): one dev user, self-approval allowed, like Development ----
function view(r: ChangeRequest): ChangeRequestView { return { request: r, isMine: true, canDecide: r.status === 'Pending' } }
function logChange(r: ChangeRequest, decision: Decision, comment: string, outcome: string): AuditEvent {
  const e: AuditEvent = { id: crypto.randomUUID(), utc: new Date().toISOString(), userDisplayName: 'Demo user', packageId: r.id, decision, comment, outcome }
  audit.push(e)
  return e
}
function submitChange(b: SubmitChange): ChangeRequestView {
  const req = { scenarioId: b.scenarioId, scope: b.scope, mode: b.mode, target: b.target ?? null }
  const d = draft(req), a = analyse(req), i = impact(req)
  const existing = changes.find(c => c.status === 'Pending' && c.package.scenarioId === a.scenarioId && c.package.scopeId === a.scope.id && c.package.modeId === a.enforcementMode.id && (c.package.target ?? null) === (a.target ?? null))
  if (existing) return view(existing)
  const r: ChangeRequest = {
    id: `CR-${String(changes.length + 1).padStart(4, '0')}`, createdUtc: new Date().toISOString(),
    requesterOid: 'dev', requesterName: 'Demo user', note: (b.note ?? '').slice(0, 500),
    package: {
      scenarioId: a.scenarioId, name: d.name, scopeId: a.scope.id, scope: d.scope, modeId: a.enforcementMode.id, mode: d.enforcementMode,
      conditions: d.conditions, rollout: a.rollout.map(s => ({ stage: s.stage, detail: s.detail })), validation: d.validation,
      prerequisites: [], conflicts: a.conflicts,
      evidence: [...(a.target ? [`Website or domain: ${a.target} (domain level, including subdomains)`] : []), `${i.usersInScope.toLocaleString()} users in scope (sample data)`, `${a.readiness.conflicts} policy conflicts identified`],
      rollback: a.target ? `Delete the custom network indicator for ${a.target} in Microsoft Defender, or set its action back to Audit. Nothing in the tenant changes until an administrator applies this plan.` : 'Return the policy to audit-only and remove the pilot assignment.', catalogueVersion: 'mock', draftPendingSme: !!a.status, target: a.target ?? null,
    },
    packageHash: 'mock-' + crypto.randomUUID().slice(0, 8), status: 'Pending',
  }
  changes.push(r)
  logChange(r, 'submitted', r.note, 'Change request submitted for approval. No production change performed.')
  return view(r)
}
function findChange(id: string): ChangeRequest {
  const r = changes.find(c => c.id === id)
  if (!r) throw new ApiError(404, { title: 'Change request not found', status: 404 }, 'Change request not found')
  return r
}
function decideChange(id: string, b: { decision: string; comment?: string }): ChangeDecisionResult {
  const r = findChange(id)
  if (r.status !== 'Pending') throw new ApiError(409, { title: 'Already decided', status: 409 }, 'Already decided')
  const approve = b.decision === 'approve'
  if (!approve && (b.comment ?? '').trim().length < 5) throw new ApiError(400, { title: 'A comment of at least 5 characters is required.', status: 400 }, 'Comment required')
  r.status = approve ? 'Approved' : 'ChangeRequested'
  r.decidedByName = 'Demo user'; r.decidedUtc = new Date().toISOString(); r.decisionComment = b.comment ?? ''
  const outcome = approve ? 'Approved in demo. No production change performed.' : 'Changes requested. Nothing was deployed.'
  const auditEvent = logChange(r, approve ? 'approve' : 'request-change', b.comment ?? '', outcome)
  return { request: r, outcome, productionChange: false, auditEvent }
}
function withdrawChange(id: string): ChangeRequest {
  const r = findChange(id)
  if (r.status !== 'Pending') throw new ApiError(409, { title: 'Already decided', status: 409 }, 'Already decided')
  r.status = 'Withdrawn'
  logChange(r, 'withdrawn', '', 'Request withdrawn by the requester.')
  return r
}
