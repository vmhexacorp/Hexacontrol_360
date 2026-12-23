import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from './client'
import type {
  AdvisorRequest, AdvisorResult, ApprovalPackage, ChatRequest, ChatResponse, AuditEvent, Conflict, ConnectorHealth, Decision,
  AdvisorSuggestion, DecisionResult, Finding, ImpactPreview, Plan, PolicyDraft, Posture, ReadinessReport,
  EntityType, LookupResponse, SignInStatus, SignInLookup, SignInSearchRequest, SignInCase, SignInEventView, SignInDiagnosis, SignInReading, DeviceEvidence, FollowUpAnswer, ChangeDraftResult, SignInExportFormat, ScenarioCatalogue, Tenant, Workload, AuditVerification, ChangeDecisionResult, ChangeRequest, ChangeRequestView, SubmitChange,
} from './types'

export const useTenant = () => useQuery({ queryKey: ['tenant'], queryFn: () => api.get<Tenant>('/tenant') })
export const usePosture = () => useQuery({ queryKey: ['posture'], queryFn: () => api.get<Posture>('/posture') })
export const useConflicts = () => useQuery({ queryKey: ['conflicts'], queryFn: () => api.get<Conflict[]>('/posture/conflicts') })
export const useWorkloadFindings = (w: Workload | undefined) =>
  useQuery({ queryKey: ['findings', w], queryFn: () => api.get<Finding[]>(`/posture/${w}`), enabled: !!w })

export const useScenarios = () => useQuery({ queryKey: ['scenarios'], queryFn: () => api.get<ScenarioCatalogue>('/scenarios') })
export const useAnalyse = () => useMutation({ mutationFn: (r: AdvisorRequest) => api.post<AdvisorResult>('/advisor/analyse', r) })
export const useAdvisorSuggestions = () => useQuery({ queryKey: ['advisor-suggestions'], queryFn: () => api.get<AdvisorSuggestion[]>('/advisor/suggestions') })
export const useLookup = (type: EntityType, q: string) =>
  useQuery({
    queryKey: ['lookup', type, q],
    queryFn: () => api.get<LookupResponse>(`/advisor/lookup?type=${type}&q=${encodeURIComponent(q)}`),
    enabled: q.length >= 2,
    retry: false,
    staleTime: 30_000,
  })
export const useAdvisorChat = () => useMutation({ mutationFn: (r: ChatRequest) => api.post<ChatResponse>('/advisor/chat', r) })
export const usePolicyDraft = () => useMutation({ mutationFn: (r: AdvisorRequest) => api.post<PolicyDraft>('/advisor/policy-draft', r) })
export const useImpactPreview = () => useMutation({ mutationFn: (r: AdvisorRequest) => api.post<ImpactPreview>('/advisor/impact-preview', r) })

export const useReadiness = () => useQuery({ queryKey: ['readiness'], queryFn: () => api.get<ReadinessReport>('/readiness') })
export function useValidate() {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: () => api.post<ReadinessReport>('/readiness/validate'),
    onSuccess: d => qc.setQueryData(['readiness'], d),
  })
}

export const usePlan = () => useQuery({ queryKey: ['plan'], queryFn: () => api.get<Plan>('/plan') })
export function useGeneratePlan() {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: () => api.post<Plan>('/plan/generate'),
    onSuccess: d => qc.setQueryData(['plan'], d),
  })
}

export const useApproval = () => useQuery({ queryKey: ['approval'], queryFn: () => api.get<ApprovalPackage>('/approvals/package') })
export const useAudit = () => useQuery({ queryKey: ['audit'], queryFn: () => api.get<AuditEvent[]>('/audit') })
export function useDecision() {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (b: { packageId: string; decision: Decision; comment?: string }) =>
      api.post<DecisionResult>('/approvals/decision', b),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['audit'] }),
  })
}

export const useAuditVerify = () => useQuery({ queryKey: ['audit-verify'], queryFn: () => api.get<AuditVerification>('/audit/verify') })
export const useChanges = () => useQuery({ queryKey: ['changes'], queryFn: () => api.get<ChangeRequestView[]>('/changes') })
function useChangeInvalidate() {
  const qc = useQueryClient()
  // Not awaited: the list refetch can remove the card, and the caller's own onSuccess must still run.
  return () => { ['changes', 'audit', 'audit-verify'].forEach(k => void qc.invalidateQueries({ queryKey: [k] })) }
}
export function useSubmitChange() {
  const inv = useChangeInvalidate()
  return useMutation({ mutationFn: (b: SubmitChange) => api.post<ChangeRequestView>('/changes', b), onSuccess: inv })
}
export function useChangeDecision() {
  const inv = useChangeInvalidate()
  return useMutation({
    mutationFn: (b: { id: string; decision: 'approve' | 'request-change'; comment?: string }) =>
      api.post<ChangeDecisionResult>(`/changes/${b.id}/decision`, { decision: b.decision, comment: b.comment }),
    onSuccess: inv,
  })
}
export function useWithdrawChange() {
  const inv = useChangeInvalidate()
  return useMutation({ mutationFn: (id: string) => api.post<ChangeRequest>(`/changes/${id}/withdraw`), onSuccess: inv })
}

export const useConnectors = () => useQuery({ queryKey: ['connectors'], queryFn: () => api.get<ConnectorHealth[]>('/connectors') })
export function useSimulateConnection() {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: () => api.post<ConnectorHealth[]>('/connectors/simulate-connection'),
    onSuccess: d => qc.setQueryData(['connectors'], d),
  })
}

// ENG-002 sign-in investigation. Identifiers go in POST bodies; only the opaque case and event ids are in a URL.
export const useSignInStatus = () =>
  useQuery({ queryKey: ['signin-status'], queryFn: () => api.get<SignInStatus>('/investigations/signin/status'), retry: false, staleTime: 60_000 })
export const useSignInLookup = () =>
  useMutation({ mutationFn: (query: string) => api.post<SignInLookup>('/investigations/signin/users/lookup', { query }) })
export const useSignInSearch = () =>
  useMutation({ mutationFn: (r: SignInSearchRequest) => api.post<SignInCase>('/investigations/signin/search', r) })
export const useSignInEvent = (caseId: string | undefined, eventId: string | undefined) =>
  useQuery({
    queryKey: ['signin-event', caseId, eventId],
    queryFn: () => api.get<SignInEventView>(`/investigations/signin/events/${encodeURIComponent(eventId!)}?caseId=${encodeURIComponent(caseId!)}`),
    enabled: !!caseId && !!eventId,
    retry: false,
    staleTime: Infinity,
  })

export const useSignInInterpret = () =>
  useMutation({ mutationFn: (v: { question: string; timeZone: string }) => api.post<SignInReading>('/investigations/signin/interpret', v) })
export const useSignInAnalyze = () =>
  useMutation({ mutationFn: (v: { caseId: string; signInIds: string[] }) => api.post<SignInDiagnosis>('/investigations/signin/analyze', v) })
/** Builds the file on the server and downloads it. The case id is opaque; nothing about the person is in the URL. */
export const exportSignIn = (caseId: string, format: SignInExportFormat, includeLocation: boolean) =>
  api.downloadPost(`/investigations/signin/${encodeURIComponent(caseId)}/export`, { format, includeLocation })

export const useSignInDevice = () =>
  useMutation({ mutationFn: (v: { caseId: string; signInId: string }) =>
    api.get<DeviceEvidence>(`/investigations/signin/events/${encodeURIComponent(v.signInId)}/device?caseId=${encodeURIComponent(v.caseId)}`) })
export const useSignInFollowUp = () =>
  useMutation({ mutationFn: (v: { caseId: string; key: string; signInId?: string | null }) =>
    api.post<FollowUpAnswer>(`/investigations/signin/${encodeURIComponent(v.caseId)}/followup`, { key: v.key, signInId: v.signInId ?? null }) })
export const useSignInChangeDraft = () =>
  useMutation({ mutationFn: (v: { caseId: string; submit: boolean; note?: string }) =>
    api.post<ChangeDraftResult>(`/investigations/signin/${encodeURIComponent(v.caseId)}/change-draft`, { submit: v.submit, note: v.note }) })
