import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useApproval, useAudit, useAuditVerify, useChangeDecision, useChanges, useDecision, useWithdrawChange } from '../api/hooks'
import type { AuditEvent, ChangeRequestView, ChangeStatus, Decision } from '../api/types'
import { QueryBoundary } from '../components/QueryBoundary'
import { useCan } from '../auth/roles'

const STATUS: Record<ChangeStatus, string> = { Pending: 'Waiting for decision', Approved: 'Approved', ChangeRequested: 'Changes requested', Withdrawn: 'Withdrawn' }
const DECISION: Record<Decision, string> = {
  approve: 'Approved', 'request-change': 'Change requested', submitted: 'Submitted', withdrawn: 'Withdrawn', 'integrity-failure': 'Integrity check failed', investigation: 'Advisor investigation', lookup: 'Advisor lookup', export: 'Advisor export', 'signin-investigation': 'Sign-in investigation',
}
const utc = (s: string) => new Date(s).toISOString().replace('T', ' ').slice(0, 19)

function ChangeCard({ v, onOutcome }: { v: ChangeRequestView; onOutcome: (m: string) => void }) {
  const can = useCan()
  const decide = useChangeDecision()
  const withdraw = useWithdrawChange()
  const [comment, setComment] = useState('')
  const r = v.request, p = r.package
  const busy = decide.isPending || withdraw.isPending
  const act = (decision: 'approve' | 'request-change') => decide.mutate({ id: r.id, decision, comment: comment.trim() || undefined }, { onSuccess: d => onOutcome(`${r.id}: ${d.outcome}`) })

  return (
    <article className={`panel ap-card ap-${r.status}`} style={{ marginTop: 12 }} aria-label={`Change request ${r.id}`}>
      <h3>{p.name} <span className="pill neutral">{STATUS[r.status]}</span>{' '}
        {p.draftPendingSme && <span className="pill draft">Draft pending SME validation</span>}</h3>
      <div className="muted">{r.id} · requested by {r.requesterName} · {utc(r.createdUtc)} UTC · Scope: {p.scope} · Mode: {p.mode}</div>
      {r.note && <div className="detail"><b>Requester note</b><br />{r.note}</div>}
      <div className="detail"><b>Why this is proposed</b><ul>{p.evidence.map(e => <li key={e}>{e}</li>)}</ul></div>
      <details>
        <summary>What exactly would change ({p.conditions.length} settings)</summary>
        <ul>{p.conditions.map(c => <li key={c}>{c}</li>)}</ul>
        <b>Rollout</b>: {p.rollout.map(s => s.stage).join(' → ')}
        <br /><b>Validation</b>: {p.validation.join(', ')}
        {p.prerequisites.length > 0 && <><br /><b>Prerequisites</b>: {p.prerequisites.join('; ')}</>}
        {p.conflicts.length > 0 && <><br /><b>Conflicts</b>: {p.conflicts.join('; ')}</>}
      </details>
      <div className="detail"><b>How to undo it</b><br />{p.rollback}</div>
      {r.status !== 'Pending' && r.decidedByName && (
        <div className="detail"><b>{STATUS[r.status]}</b> by {r.decidedByName}{r.decisionComment ? `: ${r.decisionComment}` : ''}</div>
      )}
      {r.status === 'Pending' && can.decide && (
        <>
          {v.canDecide ? (
            <>
              <label htmlFor={`c-${r.id}`} className="muted">Your reason (required if you ask for changes; no personal data)</label>
              <textarea id={`c-${r.id}`} className="textarea" rows={2} maxLength={500} value={comment} onChange={e => setComment(e.target.value)} />
              <button className="btn primary" disabled={busy} onClick={() => act('approve')}>Approve</button>{' '}
              <button className="btn" disabled={busy || comment.trim().length < 5} onClick={() => act('request-change')}>Request change</button>{' '}
            </>
          ) : (
            <p className="muted">You submitted this request, so a different approver must decide it.</p>
          )}
          {v.isMine && <button className="btn" disabled={busy} onClick={() => withdraw.mutate(r.id, { onSuccess: () => onOutcome(`${r.id}: withdrawn.`) })}>Withdraw</button>}
        </>
      )}
      <div aria-live="polite">
        {(decide.isError || withdraw.isError) && <div className="errbox" role="alert">That action was not allowed or the request has already changed.</div>}
      </div>
    </article>
  )
}

function Verify() {
  const q = useAuditVerify()
  if (!q.data) return null
  return q.data.ok
    ? <span className="pill neutral">Audit trail verified · {q.data.checked} events</span>
    : <span className="pill draft" role="alert">Audit trail check failed · {q.data.note}</span>
}

const FILTERS: { id: ChangeStatus | 'All'; label: string }[] = [
  { id: 'Pending', label: 'Waiting for decision' }, { id: 'Approved', label: 'Approved' },
  { id: 'ChangeRequested', label: 'Changes requested' }, { id: 'Withdrawn', label: 'Withdrawn' }, { id: 'All', label: 'All' },
]

function Requests({ list, canSubmit }: { list: ChangeRequestView[]; canSubmit: boolean }) {
  const [f, setF] = useState<ChangeStatus | 'All'>('Pending')
  const [notice, setNotice] = useState('')
  const n = (s: ChangeStatus) => list.filter(v => v.request.status === s).length
  if (list.length === 0) {
    return (
      <div className="panel ap-empty">
        <h3>Nothing is waiting for approval</h3>
        <p className="muted">When someone builds a plan in the Policy Advisor and sends it for approval, it shows up here with its evidence, what would change and how to roll it back.</p>
        {canSubmit
          ? <Link className="btn primary" to="/advisor">Build a plan in the Policy Advisor</Link>
          : <p className="muted">Your role is view-only. A Consultant or ProductAdmin can send plans for approval.</p>}
      </div>
    )
  }
  const shown = list.filter(v => f === 'All' || v.request.status === f)
  const waiting = n('Pending')
  return (
    <>
      <div aria-live="polite">{notice && <div className="ready">{notice} It is now under its new status filter.</div>}</div>
      <p>{waiting > 0 ? <b>{waiting} {waiting === 1 ? 'request needs' : 'requests need'} a decision.</b> : <b>Nothing is waiting. All requests have been decided.</b>}</p>
      <div className="plan-filter" role="group" aria-label="Filter requests">
        {FILTERS.map(x => (
          <button key={x.id} type="button" className="btn" aria-pressed={f === x.id} onClick={() => setF(x.id)}>
            {x.label}{x.id !== 'All' ? ` (${n(x.id)})` : ` (${list.length})`}
          </button>
        ))}
      </div>
      {shown.length === 0 ? <p className="muted">No requests in this group.</p> : shown.map(v => <ChangeCard key={v.request.id} v={v} onOutcome={setNotice} />)}
    </>
  )
}

export function Approval() {
  const changes = useChanges()
  const pkg = useApproval()
  const audit = useAudit()
  const decide = useDecision()
  const can = useCan()
  const [comment, setComment] = useState('')
  const submit = (packageId: string, decision: Decision) => decide.mutate({ packageId, decision, comment: comment.trim() || undefined })

  return (
    <>
      <section className="hero">
        <div>
          <h1>Approvals: a person signs off every change</h1>
          <p>The advisor only proposes. Nothing happens until an administrator reviews the evidence and decides. Every decision is recorded so you can prove who approved what, and when.</p>
        </div>
        <span className="pill neutral">Approving does not change your tenant</span>
      </section>

      <section className="panel" style={{ marginTop: 14 }} aria-label="How approval works">
        <ol className="ap-steps">
          <li><span className="plan-num">1</span><div><b>Propose</b><p className="muted">Someone builds a plan in the Policy Advisor and sends it here.</p></div></li>
          <li><span className="plan-num">2</span><div><b>Review</b><p className="muted">A different administrator checks the evidence, what would change and how to undo it.</p></div></li>
          <li><span className="plan-num">3</span><div><b>Decide and record</b><p className="muted">Approve, or ask for changes with a reason. The decision goes into the audit trail.</p></div></li>
        </ol>
      </section>

      <section aria-label="Change requests" style={{ marginTop: 14 }}>
        <h2>Requests</h2>
        <QueryBoundary query={changes}>
          {list => <Requests list={list} canSubmit={can.decide} />}
        </QueryBoundary>
      </section>

      <details style={{ marginTop: 14 }}>
        <summary>Example approval (for demonstration only)</summary>
        <QueryBoundary query={pkg}>
          {p => (
            <section className="two">
              <div className="panel">
                <h2>Change package</h2>
                <div className="detail"><b>{p.name}</b><br />Scope: {p.scope} · Mode: {p.mode} · Duration: {p.duration}</div>
                <div className="detail"><b>Evidence</b><br />{p.evidence.join(' · ')}</div>
                <div className="detail"><b>How to undo it</b><br />{p.rollback}</div>
              </div>
              <div className="panel">
                <h2>Decision</h2>
                {can.decide ? (
                  <>
                    <label htmlFor="comment" className="muted">Comment (optional, no personal data)</label>
                    <textarea id="comment" className="textarea" rows={2} value={comment} onChange={e => setComment(e.target.value)} />
                    <button className="btn primary" disabled={decide.isPending} onClick={() => submit(p.packageId, 'approve')}>Approve pilot</button>{' '}
                    <button className="btn" disabled={decide.isPending} onClick={() => submit(p.packageId, 'request-change')}>Request change</button>
                  </>
                ) : (
                  <p className="muted">Your role is read-only. A Consultant or ProductAdmin records the decision.</p>
                )}
                <div aria-live="polite">
                  {decide.data && <div className="ready">{decide.data.outcome}</div>}
                  {decide.isError && <div className="errbox" role="alert">Decision could not be recorded.</div>}
                </div>
              </div>
            </section>
          )}
        </QueryBoundary>
      </details>

      <section className="panel" style={{ marginTop: 14 }}>
        <h2>Audit trail <Verify /></h2>
        <p className="muted">A permanent record of who asked for, approved or rejected each change. Each entry is linked to the one before it, so editing or deleting an old entry is detected and the badge turns to a warning.</p>
        <QueryBoundary query={audit}>
          {(events: AuditEvent[]) => events.length === 0 ? <p className="muted">Nothing recorded yet. Every submission and decision will appear here.</p> : (
            <div className="tablewrap">
              <table className="table">
                <thead><tr><th>Time (UTC)</th><th>User</th><th>Package</th><th>Decision</th><th>Outcome</th></tr></thead>
                <tbody>
                  {events.map(e => (
                    <tr key={e.id}>
                      <td>{utc(e.utc)}</td>
                      <td>{e.userDisplayName}</td><td>{e.packageId}</td>
                      <td>{DECISION[e.decision] ?? e.decision}</td>
                      <td>{e.outcome}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </QueryBoundary>
      </section>
    </>
  )
}
