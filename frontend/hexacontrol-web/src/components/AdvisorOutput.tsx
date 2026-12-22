import type { AdvisorNarrative, AdvisorRequest, AdvisorResult } from '../api/types'
import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { useImpactPreview, usePolicyDraft, useSubmitChange } from '../api/hooks'
import { useCan } from '../auth/roles'

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`

export function AdvisorOutput({ result, request, narrative, onSubmitted }: {
  result: AdvisorResult; request: AdvisorRequest; narrative?: AdvisorNarrative | null; onSubmitted?: () => void
}) {
  const draft = usePolicyDraft()
  const impact = useImpactPreview()
  const submit = useSubmitChange()
  const can = useCan()
  const [asking, setAsking] = useState(false)
  const [note, setNote] = useState('')
  const r = result
  // Re-send the resolved scenario so draft/preview always match what is on screen.
  const req: AdvisorRequest = { ...request, scenarioId: r.scenarioId, scope: r.scope.id, mode: r.enforcementMode.id, target: r.target ?? null }
  const { mutate: runDraft } = draft, { mutate: runImpact } = impact
  // Both are read-only previews, so show them straight away instead of hiding them behind buttons.
  useEffect(() => { runDraft(req); runImpact(req) }, [req.scenarioId, req.scope, req.mode, req.target]) // eslint-disable-line react-hooks/exhaustive-deps

  return (
    <div className="answer">
      <b>Recommended coordinated control design</b>{' '}
      <span className="pill neutral">{r.scenarioId} · {r.scope.label} · {r.enforcementMode.label}</span>{' '}
      {r.status && <span className="pill draft">Draft pending SME validation</span>}
      <p className="muted">{r.objective}</p>

      {r.recommendations.map((rec, i) => {
        const note = narrative?.items.find(n => n.controlId === rec.controlId)
        return (
        <div className="detail" key={`${rec.controlId ?? rec.workload}-${i}`}>
          <b>{rec.workload}</b>{rec.controlId && <span className="muted"> · {rec.controlId}</span>}<br />
          {note ? (
            <>
              <span>{note.text}</span>
              <details>
                <summary className="muted">Catalogue control text</summary>
                {rec.action}
              </details>
            </>
          ) : rec.action}
          {rec.prerequisites.length > 0 && (
            <ul>{rec.prerequisites.map(p => <li key={p}>Prerequisite: {p}</li>)}</ul>
          )}
        </div>
        )
      })}

      <div className={`ready${r.readiness.score === null ? ' pending' : ''}`}>
        {r.readiness.score === null ? 'Readiness pending SME validation' : `Readiness ${r.readiness.score}%`}
        {' · '}{plural(r.readiness.prerequisites, 'prerequisite', 'prerequisites')}
        {' · '}{plural(r.readiness.conflicts, 'policy conflict', 'policy conflicts')}
        {' · '}administrator approval required
      </div>

      {narrative && narrative.risks.length > 0 && (
        <div className="detail">
          <b>Key risks</b> <span className="pill neutral">AI-written · checked against catalogue</span>
          <ul>{narrative.risks.map(x => <li key={x}>{x}</li>)}</ul>
        </div>
      )}
      {narrative && narrative.nextSteps.length > 0 && (
        <div className="detail">
          <b>Suggested next steps</b> <span className="pill neutral">AI-written · checked against catalogue</span>
          <ol>{narrative.nextSteps.map(x => <li key={x}>{x}</li>)}</ol>
        </div>
      )}

      {r.conflicts.length > 0 && (
        <div className="detail">
          <b>Conflicts</b>
          <ul>{r.conflicts.map(c => <li key={c}>{c}</li>)}</ul>
        </div>
      )}

      <div className="detail">
        <b>Rollout</b><br />
        {r.rollout.map(s => s.stage).join(' → ')}
      </div>

      <div className="detail">
        <b>Validation tests</b>
        <ul>{r.validationTests.map(t => <li key={t}>{t}</li>)}</ul>
      </div>

      <div className="detail">
        <b>Assumptions</b>
        <ul>{r.assumptions.map(a => <li key={a}>{a}</li>)}</ul>
        <b>Sources</b>
        <ul>{r.sources.map(s => <li key={s.controlId}>{s.controlId} · catalogue {s.catalogueVersion}</li>)}</ul>
      </div>

      <p><b>Admin review required.</b> Recommendation only: nothing is deployed to any tenant.</p>

      <p className="muted">Below: the policy as it would be set up, and who it would affect. Both are previews. Nothing is changed.</p>
      {can.decide && !submit.data && (
        <button className="btn" type="button" aria-expanded={asking} onClick={() => setAsking(v => !v)}>Send for approval</button>
      )}

      {asking && !submit.data && (
        <div className="detail">
          <label htmlFor="cr-note" className="muted">Note for the approver (optional, max 500 characters, no personal data)</label>
          <textarea id="cr-note" className="textarea" rows={2} maxLength={500} value={note} onChange={e => setNote(e.target.value)} />
          <p className="muted">The approver sees the plan as rebuilt by the server, not this screen. Nothing is deployed.</p>
          <button className="btn primary" type="button" disabled={submit.isPending}
            onClick={() => submit.mutate({ scenarioId: r.scenarioId, scope: req.scope, mode: req.mode, target: req.target ?? null, note: note.trim() || undefined }, { onSuccess: () => onSubmitted?.() })}>
            Submit request
          </button>
        </div>
      )}

      <div aria-live="polite">
        {draft.data && (
          <div className="detail">
            <span className="pill draft">{draft.data.label}</span>
            {draft.data.status && <> <span className="pill draft">Draft pending SME validation</span></>}
            <div><b>The policy, step by step</b></div>
            <div>Name: {draft.data.name}</div>
            <div>Scope: {draft.data.scope}</div>
            <div>Mode: {draft.data.enforcementMode}</div>
            <ul>{draft.data.conditions.map(c => <li key={c}>{c}</li>)}</ul>
            <div>Validation: {draft.data.validation.join(', ')}</div>
          </div>
        )}
        {impact.data && (
          <div className="detail">
            <b>Who this would affect</b>
            <div>{impact.data.usersInScope.toLocaleString()} people in scope</div>
            <div>
              {impact.data.devicesReady === null
                ? 'Device readiness split: placeholder pending the Product Owner'
                : `${impact.data.devicesReady} devices ready; ${impact.data.devicesNeedingRemediation} need remediation`}
            </div>
            <div>{plural(impact.data.conflicts, 'policy conflict requires', 'policy conflicts require')} administrator review</div>
            {impact.data.note && <div className="muted">{impact.data.note}</div>}
          </div>
        )}
        {submit.data && (
          <div className="ready">Sent for approval as {submit.data.request.id}. <Link to="/approval">Open approvals</Link></div>
        )}
        {submit.isError && <div className="errbox" role="alert">Could not send for approval. You may already have too many requests waiting.</div>}
        {(draft.isError || impact.isError) && <div className="errbox" role="alert">Could not complete that request.</div>}
      </div>
    </div>
  )
}
