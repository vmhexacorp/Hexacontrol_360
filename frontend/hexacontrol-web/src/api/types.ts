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
  parameter?: string | null
}
export interface ScenarioCatalogue {
  scenarios: ScenarioInfo[]
  scopes: ScopeOption[]
  modes: ModeOption[]
}

export interface AdvisorRequest {
  target?: string | null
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
  /** The website or domain a scenario such as "Block a website" is about. */
  target?: string | null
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
  /** People, groups and devices chosen with @. The only way a name is sent: free-text names are not used. */
  picked?: PickedEntity[]
  /** The browser's IANA time zone, so "yesterday" means the user's yesterday. */
  timeZone?: string
  /** From the previous answer, so a follow-up such as "and last week?" keeps its subject. */
  context?: AnswerContext
  previousType?: RequestType
}
export type EntityType = 'user' | 'group' | 'device'
export interface PickedEntity { type: EntityType; id: string; label: string }
export interface DirectoryEntity extends PickedEntity { detail?: string | null }
export interface LookupResponse { items: DirectoryEntity[]; missingPermissions: string[] }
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
  /** The answer card (spec section 6). Older servers do not send it, so the page falls back to the fields above. */
  answer?: AdvisorAnswer | null
}

export type RequestType = 'GENERAL_KNOWLEDGE' | 'TENANT_QUERY' | 'INVESTIGATION' | 'REPORT' | 'CHANGE_DRAFT'
export type AnswerStatus = 'answered' | 'needs_clarification' | 'partial' | 'unsupported' | 'error'
export type Confidence = 'confirmed' | 'likely' | 'unknown'

/** Where an answer came from. missingPermissions names a refused permission so "no access" is never shown as "no results". */
export interface EvidenceItem {
  workload: string
  source: string
  collectedAt: string
  scope: string
  missingPermissions: string[]
  limits: string[]
}
export interface AnswerBlock {
  kind: 'Metrics' | 'Table' | 'Timeline' | 'Steps' | 'PolicyDraft' | 'Links'
  title?: string | null
  timeline?: TimelineItem[] | null
  table?: TableData | null
  items?: string[] | null
  links?: GuidanceSource[] | null
  policy?: AdvisorResult | null
  metrics?: { label: string; value: string }[] | null
}
/** Rows holds the first page (50). total is the full count. Pageable tables load more from the answer's rows endpoint. Cells are plain text. */
export interface TableData { columns: string[]; rows: string[][]; total: number; pageable?: boolean }
export interface RowsResponse { rows: string[][]; total: number; offset: number }
export interface TimelineItem { at: string; title: string; detail?: string | null; status: 'ok' | 'warn' | 'bad' }
export interface AnswerContext { userToken?: string | null; groupToken?: string | null; from?: string | null; to?: string | null; eventId?: string | null; app?: string | null; rule?: string | null; topic?: string | null; filter?: string | null; domain?: string | null; goal?: string | null; scopeId?: string | null; modeId?: string | null; scenario?: string | null }
export interface NextAction { label: string; kind: 'ask' | 'export' | 'draft' | 'portal_link' | 'open-signin'; value: string }
export interface AdvisorAnswer {
  requestType: RequestType
  status: AnswerStatus
  headline: string
  confidence: Confidence
  evidence: EvidenceItem[]
  blocks: AnswerBlock[]
  unknowns: string[]
  nextActions: NextAction[]
  context: AnswerContext
  /** "Documentation, not your tenant" for library answers. */
  label?: string | null
  /** Id of the table copy kept on the server for 30 minutes, for paging and the CSV download. */
  exportId?: string | null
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
export type Decision = 'approve' | 'request-change' | 'submitted' | 'withdrawn' | 'integrity-failure' | 'investigation' | 'lookup' | 'export' | 'signin-investigation'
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
  target?: string | null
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
export interface SubmitChange { scenarioId: string; scope: string; mode: string; note?: string; target?: string | null }
export interface ChangeDecisionResult { request: ChangeRequest; outcome: string; productionChange: false; auditEvent: AuditEvent }
export interface AuditVerification { ok: boolean; checked: number; brokenAtIndex: number | null; note: string }


// ---- ENG-002 sign-in investigation (/investigate/signin) ----
export interface SignInStatus {
  enabled: boolean
  roleAllowed: boolean
  defaultHalfWindowMinutes: number
  maxWindowDays: number
  maxEvents: number
  retentionDays: number
  apps: string[]
  deviceCorrelation?: boolean
  followUps?: { key: string; title: string }[]
}
export interface SignInUser { id: string; displayName: string; userPrincipalName: string; enabled: boolean }
export interface SignInLookup { users: SignInUser[]; state: string; missingPermissions: string[]; notes: string[] }
export interface SignInSearchRequest {
  subjectUserId: string
  date: string
  endDate?: string | null
  time?: string | null
  halfWindowMinutes?: number | null
  timeZone?: string | null
  app?: string | null
  correlationId?: string | null
}
export interface CaPolicyResult { name: string; result: string; grantControls: string[]; sessionControls: string[]; isReportOnly: boolean }
export type SignInOutcome = 'success' | 'failure' | 'interrupted'
/** Text fields come from Microsoft's record and from tenant names: untrusted, render as text only. */
export interface SignInEventRow {
  id: string
  timeUtc: string
  app: string
  client?: string | null
  correlationId?: string | null
  requestId: string
  outcome: SignInOutcome
  errorCode: number
  failureReason?: string | null
  additionalDetails?: string | null
  caStatus?: string | null
  caPolicies: CaPolicyResult[] | null
  ip?: string | null
  location?: string | null
  deviceId?: string | null
  deviceName?: string | null
  requirement?: string | null
}
export type SignInState = 'ok' | 'no-events' | 'no-permission' | 'no-licence' | 'outside-retention' | 'throttled' | 'connector-off' | 'error'
export interface SignInCase {
  caseId: string
  tenantId: string
  subjectUserId: string
  subjectDisplayName: string
  windowUtc: { from: string; to: string }
  timeZone: string
  appFilter?: string | null
  events: SignInEventRow[]
  selectedSignInIds: string[]
  evidenceStatus: 'COMPLETE' | 'PARTIAL' | 'UNAVAILABLE'
  state: SignInState
  findings: { type: string; certainty: 'CONFIRMED' | 'LIKELY' | 'UNKNOWN'; rank: number; evidenceIds: string[]; summary: string }[]
  recommendedChecks: { text: string; portalUrl?: string | null; validate: string }[]
  limitations: string[]
  missingPermissions: string[]
  collectedAt: string
  changeStatus: 'NOT_DEPLOYED'
  interpretedScope: string
  truncated: boolean
}
export interface SignInEventView {
  event: SignInEventRow
  applied: CaPolicyResult[] | null
  reportOnly: CaPolicyResult[] | null
  caDetailsAvailable: boolean
  notes: string[]
}

// ---- ENG-002 Phase 2: diagnosis, reading a question, export ----
export type Certainty = 'CONFIRMED' | 'LIKELY' | 'UNKNOWN'
export interface SignInFinding { type: string; certainty: Certainty; rank: number; evidenceIds: string[]; summary: string }
export interface SignInCheck { text: string; portalUrl?: string | null; validate: string }
/** Text comes from Microsoft's records and the playbook: render as text; only portalUrl becomes a link, and only if https on microsoft.com. */
export interface SignInDiagnosis {
  caseId: string
  multiEvent: boolean
  certainty: Certainty
  headline: string
  findings: SignInFinding[]
  recommendedChecks: SignInCheck[]
  limitations: string[]
  playbookStatus: string
  analysedIds: string[]
}
export interface SignInReading { person?: string | null; date?: string | null; time?: string | null; app?: string | null; timeZone: string; missing: string[]; understood: string }
export type SignInExportFormat = 'json' | 'csv' | 'print'

// ---- ENG-002 Phase 3: device, follow-ups, change draft ----
export interface DeviceEvidence {
  signInId: string
  state: 'ok' | 'not-found' | 'no-device' | 'ambiguous' | 'no-permission' | 'throttled' | 'connector-off' | 'error'
  certainty: Certainty
  summary: string
  device: { compliance: string; operatingSystem?: string | null; osVersion?: string | null; lastSync?: string | null } | null
  missingPermissions: string[]
  notes: string[]
}
export interface FollowUpAnswer { key: string; title: string; answer: string; evidenceIds: string[]; limitations: string[] }
export interface ChangeDraftResult { package: ChangePackage; submitted: boolean; requestId: string | null; productionChange: false }
