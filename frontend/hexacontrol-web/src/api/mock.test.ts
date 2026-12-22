import { describe, expect, it } from 'vitest'
import { mockRequest, resetMock } from './mock'
import { ApiError } from './errors'
import type { AdvisorResult, ChatResponse, Posture, ReadinessReport } from './types'

const req = { scenarioId: 'PA-01', scope: 'finance', mode: 'audit-warn-block' }

describe('mock API mirrors the spec seed', () => {
  it('posture matches the mandatory sample values', async () => {
    const p = await mockRequest<Posture>('GET', '/posture')
    expect(p.overallScore).toBe(72)
    expect(p.prioritizedGaps).toBe(23)
    expect(p.workloads.map(w => [w.label, w.score, w.improvements])).toEqual([
      ['Defender', 74, 12], ['Entra', 68, 8], ['Intune', 81, 6], ['Purview', 54, 16], ['Azure', 76, 9],
    ])
  })

  it('PA-01 readiness counts equal the generated lists', async () => {
    const r = await mockRequest<AdvisorResult>('POST', '/advisor/analyse', req)
    expect(r.readiness).toEqual({ score: 82, prerequisites: 3, conflicts: 1 })
    expect(r.recommendations.flatMap(x => x.prerequisites)).toHaveLength(r.readiness.prerequisites)
    expect(r.conflicts).toHaveLength(r.readiness.conflicts)
    expect(r.adminReviewRequired).toBe(true)
  })

  it('draft-pending-SME scenarios carry the marker', async () => {
    const r = await mockRequest<AdvisorResult>('POST', '/advisor/analyse', { ...req, scenarioId: 'PA-02' })
    expect(r.status).toBe('draft-pending-SME')
    expect(r.readiness.score).toBeNull()
  })

  it('refuses unsupported free text with the supported scenarios', async () => {
    const err = await mockRequest('POST', '/advisor/analyse', { prompt: 'Delete all mailboxes', scope: 'finance', mode: 'audit-only' }).catch((e: unknown) => e) as ApiError
    expect(err).toBeInstanceOf(ApiError)
    expect(err.status).toBe(422)
    expect(err.problem?.supportedScenarios).toHaveLength(3)
  })

  it('validate flips rows to Ready except the Defender endpoint row', async () => {
    resetMock()
    const r = await mockRequest<ReadinessReport>('POST', '/readiness/validate')
    expect(r.rows.map(x => x.readiness)).toEqual(['Ready', 'Ready', 'Partial', 'Ready'])
    expect(r.counters).toEqual({ readyPercent: 82, prerequisiteGaps: 3, conflicts: 1 })
  })

  it('chat mirrors Deterministic mode: engine result, or out_of_scope with the supported list', async () => {
    const ok = await mockRequest<ChatResponse>('POST', '/advisor/chat', { message: 'Protect Finance documents from public AI websites', scope: 'finance', mode: 'audit-warn-block', history: [] })
    expect(ok.source).toBe('deterministic')
    expect(ok.result?.scenarioId).toBe('PA-01')
    const no = await mockRequest<ChatResponse>('POST', '/advisor/chat', { message: 'Delete all mailboxes', scope: 'finance', mode: 'audit-only', history: [] })
    expect(no.intent).toBe('out_of_scope')
    expect(no.result).toBeNull()
    expect(no.supportedScenarios).toHaveLength(3)
  })
})
