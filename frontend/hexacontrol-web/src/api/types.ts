// Mirrors the backend DTOs (see hexacontrol-backend-dotnet, "API contract"). camelCase JSON.

export type Workload = 'defender' | 'entra' | 'intune' | 'purview' | 'azure'
export type Role = 'Viewer' | 'Consultant' | 'ProductAdmin'
export type Tone = 'ok' | 'warn' | 'bad'

export interface WorkloadPosture {
  workload: Workload
  label: string
  score: number
  improvements: number
  color: string
  facts: string[]
}

export interface Priority {
  title: string
  detail: string
  severity: 'Critical' | 'High'
}

export interface Posture {
  overallScore: number
  prioritizedGaps: number
  workloads: WorkloadPosture[]
  priorities: Priority[]
}

export type FindingStatus = 'Healthy' | 'Attention' | 'Critical' | 'Unavailable' | 'Info' | 'Sample'

export interface DetailMetric { label: string; value: string; tone?: 'ok' | 'warn' | 'bad' | null }
export interface BreakdownItem { label: string; count: number; tone?: 'ok' | 'warn' | 'bad' | null }
export interface DetailBreakdown { title: string; items: BreakdownItem[]; note?: string | null }
export interface DetailTable { title: string; columns: string[]; rows: string[][]; note?: string | null }
/** Aggregate evidence only: counts, buckets, policy / control / role names. Never user or device names. */
export interface FindingDetail {
  metrics?: DetailMetric[] | null
  breakdowns?: DetailBreakdown[] | null
  tables?: DetailTable[] | null
}

export interface Finding {
  findingId: string
  controlId: string
  currentState: string
  // Not authored for every finding (e.g. sample data); the drawer shows only what exists.
  recommendedState?: string | null
  affectedScope?: string | null
  businessImpact?: string | null
  nextAction?: string | null
  status?: FindingStatus | null
  source?: string | null
  detail?: FindingDetail | null
  collectedAt?: string | null
}

export interface Conflict {
  control: string
  observed: string
  conflict: string
  tone: Tone
  recommendation: string
}

export interface ScopeOption {
  id: string
  label: string
  users: number
  devicesReady?: number | null
  devicesNeedingRemediation?: number | null
}
export interface ModeOption { id: string; label: string }
export interface ScenarioInfo {
  scenarioId: string
  chip: string
  prompt: string
  objective: string
  status?: 'draft-pending-SME'
}
export interface ScenarioCatalogue {
  scenarios: ScenarioInfo[]
  scopes: ScopeOption[]
  modes: ModeOption[]
}

export interface AdvisorRequest {
  scenarioId?: string
  prompt?: string
  scope: string
  mode: string
}

export interface Recommendation {
  controlId?: string
  workload: string
  action: string
  prerequisites: string[]
}

export interface AdvisorResult {
  scenarioId: string
  objective: string
  scope: ScopeOption
  enforcementMode: ModeOption
  recommendations: Recommendation[]
  /** score is null while the scenario content is draft-pending-SME. */
  readiness: { score: number | null; prerequisites: number; conflicts: number }
  conflicts: string[]
  rollout: { stage: string; detail: string }[]
  validationTests: string[]
  assumptions: string[]
  sources: { controlId: string; catalogueVersion: string }[]
  adminReviewRequired: true
  mode: 'recommendation-only'
  status?: 'draft-pending-SME'
  generatedAt: string
}

export interface ChatTurn {
  role: 'user' | 'assistant'
  content: string
}
export interface ChatRequest {
  message: string
  scope: string
  mode: string
  history: ChatTurn[]
}
/** source "agent": model used read-only tenant tools; "llm": model chose the scenario, engine built result.
 *  "fallback": LLM unavailable, deterministic answer. */
export interface AdvisorNarrative {
  summary: string
  items: { controlId: string; text: string }[]
  risks: string[]
  nextSteps: string[]
}
export interface ChatResponse {
  source: 'agent' | 'llm' | 'fallback' | 'deterministic'
  intent: 'recommend' | 'clarify' | 'out_of_scope' | 'answer'
  message: string
  result: AdvisorResult | null
  clarifyingQuestion: string | null
  notice: string | null
  supportedScenarios: ScenarioInfo[] | null
  catalogueVersion: string
  /** Model-written explanation of the engine result; null when unavailable or rejected by the grounding check. */
  narrative?: AdvisorNarrative | null
  /** Plain-language list of what the agent looked at ("Read Entra findings"). Present when source is "agent". */
  steps?: string[] | null
  /** How far to trust an agent answer: validated = built from a catalogue scenario; ai-suggested = from the curated guidance library only. */
  tier?: 'validated' | 'ai-suggested' | 'general' | null
  /** Citations chosen by the server from the guidance library, never by the model. */
  sources?: GuidanceSource[] | null
}

export interface GuidanceSource { id: string; title: string; url: string }

/** Proactive "start here" card, derived from the tenant's current top priorities. */
export interface AdvisorSuggestion {
  scenarioId: string
  title: string
  why: string
  prompt: string
  severity: 'Critical' | 'High'
}

export interface PolicyDraft {
  label: 'DRAFT, NOT DEPLOYED'
  name: string
  scope: string
  enforcementMode: string
  conditions: string[]
  validation: string[]
  status?: 'draft-pending-SME'
}

export interface ImpactPreview {
  usersInScope: number
  /** null where the Product Owner has not supplied the device split (placeholder). */
  devicesReady: number | null
  devicesNeedingRemediation: number | null
  conflicts: number
  placeholder: boolean
  note?: string
}

export type ReadinessState = 'Ready' | 'Partial' | 'Gap' | 'Conflict' | 'Checking'
export interface ReadinessRow {
  capability: string
  observedState: string
  readiness: ReadinessState
  action: string
}
export interface ReadinessReport {
  validated: boolean
  rows: ReadinessRow[]
  counters: { readyPercent: number; prerequisiteGaps: number; conflicts: number }
}

export type Bucket = 'Do Now' | '30 days' | '60 days' | '90 days'
export interface PlanItem {
  priority: number
  title: string
  risk: string
  tone: Tone
  effort: string
  status: string
  bucket: Bucket
}
export interface PlanWeek { week: number; name: string; detail: string }
export interface Plan { items: PlanItem[]; timeline: PlanWeek[] | null }

export interface ApprovalPackage {
  packageId: string
  name: string
  scope: string
  mode: string
  duration: string
  evidence: string[]
  rollback: string
}
export type Decision = 'approve' | 'request-change' | 'submitted' | 'withdrawn' | 'integrity-failure'
export interface AuditEvent {
  id: string
  utc: string
  userDisplayName: string
  packageId: string
  decision: Decision
  comment: string
  outcome: string
}
export interface DecisionResult { outcome: string; productionChange: false; auditEvent: AuditEvent }

export interface ConnectorHealth {
  connector: string
  state: 'Not connected' | 'Healthy' | 'Error' | 'Mock'
  lastCollection: string | null
  errorMessage?: string
}

export interface Tenant { tenantName: string; syntheticData: boolean }

export interface ProblemDetails {
  title: string
  status: number
  detail?: string
  supportedScenarios?: ScenarioInfo[]
}

export type ChangeStatus = 'Pending' | 'Approved' | 'ChangeRequested' | 'Withdrawn'
export interface ChangePackage {
  scenarioId: string
  name: string
  scopeId: string
  scope: string
  modeId: string
  mode: string
  conditions: string[]
  rollout: { stage: string; detail: string }[]
  validation: string[]
  prerequisites: string[]
  conflicts: string[]
  evidence: string[]
  rollback: string
  catalogueVersion: string
  draftPendingSme: boolean
}
export interface ChangeRequest {
  id: string
  createdUtc: string
  requesterOid: string
  requesterName: string
  note: string
  package: ChangePackage
  packageHash: string
  status: ChangeStatus
  decidedByName?: string | null
  decidedUtc?: string | null
  decisionComment?: string | null
}
export interface ChangeRequestView { request: ChangeRequest; isMine: boolean; canDecide: boolean }
export interface SubmitChange { scenarioId: string; scope: string; mode: string; note?: string }
export interface ChangeDecisionResult { request: ChangeRequest; outcome: string; productionChange: false; auditEvent: AuditEvent }
export interface AuditVerification { ok: boolean; checked: number; brokenAtIndex: number | null; note: string }
