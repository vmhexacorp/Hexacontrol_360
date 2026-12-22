// DEV-ONLY stand-in for the .NET API (enabled with VITE_USE_MOCK=true).
// It mirrors the backend contract and holds the spec's seed values so components never hard-code them.
// Replace with the real API: nothing else in the UI imports this file except client.ts.
import { ApiError } from './errors'
import type {
  AdvisorRequest, AdvisorResult, ApprovalPackage, ChatRequest, ChatResponse, AuditEvent, Conflict, ConnectorHealth, Decision,
  AdvisorSuggestion, DecisionResult, Finding, ImpactPreview, Plan, PlanItem, PolicyDraft, Posture, ReadinessReport,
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
      keywords[s.scenarioId].some(k => text.includes(k)),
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

function chat(req: ChatRequest): ChatResponse {
  try {
    const r = analyse({ prompt: req.message, scope: req.scope, mode: req.mode })
    return { source: 'deterministic', intent: 'recommend', message: r.objective, result: r, clarifyingQuestion: null, notice: null, supportedScenarios: null, catalogueVersion: 'mock-dev' }
  } catch (e) {
    if (e instanceof ApiError && e.status === 422) {
      return { source: 'deterministic', intent: 'out_of_scope', message: e.message, result: null, clarifyingQuestion: null, notice: 'Outside the supported catalogue. Choose one of the supported scenarios.', supportedScenarios: catalogue.scenarios, catalogueVersion: 'mock-dev' }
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
    name: r.scenarioId === 'PA-01' ? 'Finance – Public AI Data Protection' : r.objective,
    scope: `${r.scope.label} + managed devices`,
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
    detail: {
      metrics: [{ label: 'Open incidents', value: '3' }, { label: 'High severity', value: '0', tone: 'ok' }],
      breakdowns: [{ title: 'Severity', items: [{ label: 'Medium', count: 3, tone: 'warn' }] }],
      tables: [{ title: 'Top improvement actions', columns: ['Action', 'Points', 'Effort'], rows: [['Turn on ASR rules in block mode', '+12', 'Moderate'], ['Require MFA for admins', '+10', 'Low']] }],
    },
  },
}

function findings(w: Workload): Finding[] {
  const wl = posture.workloads.find(x => x.workload === w)
  if (!wl) throw new ApiError(404, { title: 'Unknown workload', status: 404 }, 'Unknown workload')
  return wl.facts.map((f, i) => ({
    findingId: `${w}-${i + 1}`, controlId: `${w.toUpperCase()}-MOCK-${i + 1}`, currentState: f,
    status: 'Sample' as const, source: 'Sample data (mock mode)',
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
  validated = false; planGenerated = false; connected = false; audit.length = 0; changes.length = 0
}

export async function mockRequest<T>(method: string, path: string, body?: unknown): Promise<T> {
  const out = route(method, path, body)
  return structuredClone(out) as T
}

function route(method: string, path: string, body: unknown): unknown {
  const key = `${method} ${path}`
  const cm = /^POST \/changes\/([\w-]+)\/(decision|withdraw)$/.exec(key)
  if (cm) return cm[2] === 'decision' ? decideChange(cm[1], body as { decision: string; comment?: string }) : withdrawChange(cm[1])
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
  const req = { scenarioId: b.scenarioId, scope: b.scope, mode: b.mode }
  const d = draft(req), a = analyse(req), i = impact(req)
  const existing = changes.find(c => c.status === 'Pending' && c.package.scenarioId === a.scenarioId && c.package.scopeId === a.scope.id && c.package.modeId === a.enforcementMode.id)
  if (existing) return view(existing)
  const r: ChangeRequest = {
    id: `CR-${String(changes.length + 1).padStart(4, '0')}`, createdUtc: new Date().toISOString(),
    requesterOid: 'dev', requesterName: 'Demo user', note: (b.note ?? '').slice(0, 500),
    package: {
      scenarioId: a.scenarioId, name: d.name, scopeId: a.scope.id, scope: d.scope, modeId: a.enforcementMode.id, mode: d.enforcementMode,
      conditions: d.conditions, rollout: a.rollout.map(s => ({ stage: s.stage, detail: s.detail })), validation: d.validation,
      prerequisites: [], conflicts: a.conflicts,
      evidence: [`${i.usersInScope.toLocaleString()} users in scope (sample data)`, `${a.readiness.conflicts} policy conflicts identified`],
      rollback: 'Return the policy to audit-only and remove the pilot assignment.', catalogueVersion: 'mock', draftPendingSme: !!a.status,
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
