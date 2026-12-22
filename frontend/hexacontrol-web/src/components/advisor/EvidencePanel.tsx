import type { EvidenceItem } from '../../api/types'

const when = (iso: string) => {
  const d = new Date(iso)
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' })
}

/** Where an answer came from, when, and what could not be checked. Plain text only: tenant strings are never rendered as HTML. */
export function EvidenceList({ evidence }: { evidence: EvidenceItem[] }) {
  if (evidence.length === 0) return <p className="muted">No tenant records were read for this answer.</p>
  return (
    <div className="ad-evidence-list">
      {evidence.map((e, i) => (
        <dl key={`${e.workload}-${i}`}>
          <dt>Source</dt><dd>{e.workload}: {e.source}</dd>
          <dt>Collected</dt><dd>{when(e.collectedAt)}</dd>
          <dt>Scope</dt><dd>{e.scope}</dd>
          <dt>Missing access</dt>
          <dd>{e.missingPermissions.length ? e.missingPermissions.join(', ') + ' (ask an administrator to grant it)' : 'None'}</dd>
          {e.limits.length > 0 && (<><dt>Limits</dt><dd><ul>{e.limits.map(l => <li key={l}>{l}</li>)}</ul></dd></>)}
        </dl>
      ))}
    </div>
  )
}

/** Right-hand column (wide screens): evidence for the latest answer. */
export function EvidencePanel({ evidence }: { evidence: EvidenceItem[] | null }) {
  return (
    <aside className="panel ad-evidence" aria-labelledby="ev-title">
      <h2 id="ev-title">Evidence</h2>
      {evidence
        ? <EvidenceList evidence={evidence} />
        : <p className="muted">For every answer this shows where the information came from, when it was collected, and what could not be checked.</p>}
    </aside>
  )
}
