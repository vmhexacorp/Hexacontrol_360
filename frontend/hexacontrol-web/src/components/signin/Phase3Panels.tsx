import { useState } from 'react'
import { Link } from 'react-router-dom'
import { ApiError } from '../../api/client'
import { useSignInChangeDraft, useSignInDevice, useSignInFollowUp } from '../../api/hooks'
import type { SignInStatus } from '../../api/types'

const say = (e: unknown, fallback: string) =>
  e instanceof ApiError && e.status === 429 ? 'Too many requests in a short time. Wait a minute and try again.'
    : e instanceof ApiError && e.status === 404 ? 'This case has expired. Search again.'
      : e instanceof ApiError && e.status === 400 ? (e.problem?.detail ?? fallback)
        : e instanceof ApiError && e.status === 409 ? (e.problem?.detail ?? fallback) : fallback

/** What Intune says about the device used in this sign-in. Unknown is shown as unknown, never as fine. */
export function DeviceCheck({ caseId, signInId }: { caseId: string; signInId: string }) {
  const m = useSignInDevice()
  const d = m.data && m.data.signInId === signInId ? m.data : null
  return (
    <section className="si-device" aria-label="Device">
      <h4>Device in Intune</h4>
      <button type="button" className="btn" disabled={m.isPending} onClick={() => m.mutate({ caseId, signInId })}>{m.isPending ? 'Checking…' : 'Check the device'}</button>
      <div aria-live="polite">
        {m.isError && <p className="errbox" role="alert">{say(m.error, 'The device could not be checked. Please try again.')}</p>}
        {d && (
          <>
            <p><span className={`pill ${d.certainty === 'CONFIRMED' ? 'ok' : 'neutral'}`}><span aria-hidden="true">{d.certainty === 'CONFIRMED' ? '✔' : '?'}</span> {d.certainty === 'CONFIRMED' ? 'Known' : 'Unknown'}</span> {d.summary}</p>
            {d.device && (
              <dl className="si-dl">
                <div><dt>Compliance</dt><dd>{d.device.compliance}</dd></div>
                <div><dt>System</dt><dd>{[d.device.operatingSystem, d.device.osVersion].filter(Boolean).join(' ') || 'Not reported'}</dd></div>
              </dl>
            )}
            {d.missingPermissions.length > 0 && <p className="si-warn">Missing permission: {d.missingPermissions.join(', ')}</p>}
            {d.notes.map(n => <p key={n} className="muted">{n}</p>)}
          </>
        )}
      </div>
    </section>
  )
}

/** Fixed questions about the case already on screen. Nothing new is read and no free text is sent. */
export function FollowUps({ caseId, selected, status }: { caseId: string; selected: string | null; status: SignInStatus }) {
  const m = useSignInFollowUp()
  const qs = status.followUps ?? []
  if (qs.length === 0) return null
  return (
    <section aria-label="Follow-up questions">
      <h3>Ask a follow-up</h3>
      <div className="si-actions" role="group" aria-label="Follow-up questions">
        {qs.map(q => <button key={q.key} type="button" className="btn" disabled={m.isPending} onClick={() => m.mutate({ caseId, key: q.key, signInId: selected })}>{q.title}</button>)}
      </div>
      <div aria-live="polite">
        {m.isError && <p className="errbox" role="alert">{say(m.error, 'The question could not be answered. Please try again.')}</p>}
        {m.data && (
          <div className="si-followup">
            <p><b>{m.data.title}</b> {m.data.answer}</p>
            <ul className="si-limits">{m.data.limitations.map(l => <li key={l}>{l}</li>)}</ul>
          </div>
        )}
      </div>
    </section>
  )
}

/** A recommendation an approver can read. It names no person and applies nothing. */
export function ChangeDraftPanel({ caseId, ready }: { caseId: string; ready: boolean }) {
  const m = useSignInChangeDraft()
  const [note, setNote] = useState('')
  const r = m.data
  return (
    <section aria-label="Change draft">
      <h3>Recommend a follow-up</h3>
      {!ready ? <p className="muted">Analyse a sign-in first. Then you can write the findings up for an approver.</p> : (
        <>
          <div className="si-actions">
            <button type="button" className="btn" disabled={m.isPending} onClick={() => m.mutate({ caseId, submit: false })}>Create change draft</button>
            {r && !r.submitted && <button type="button" className="btn primary" disabled={m.isPending} onClick={() => m.mutate({ caseId, submit: true, note: note.trim() || undefined })}>Submit for approval</button>}
          </div>
          <div aria-live="polite">
            {m.isError && <p className="errbox" role="alert">{say(m.error, 'The draft could not be made. Please try again.')}</p>}
            {r && (
              <div className="si-draft">
                <p><b>{r.package.name}</b></p>
                <p className="muted">Recommendation only. Nothing is changed in your tenant, and no person is named.</p>
                <ul>{r.package.conditions.map(c => <li key={c}>{c}</li>)}</ul>
                {r.package.prerequisites.length > 0 && <ul>{r.package.prerequisites.map(c => <li key={c}>{c}</li>)}</ul>}
                {!r.submitted && (
                  <label>Note for the approver (optional)
                    <input value={note} maxLength={500} onChange={e => setNote(e.target.value)} />
                  </label>
                )}
                {r.submitted && <p role="status"><b>Sent for approval</b> as {r.requestId}. Someone other than you must decide it. <Link to="/approval">Open approvals</Link></p>}
              </div>
            )}
          </div>
        </>
      )}
    </section>
  )
}
