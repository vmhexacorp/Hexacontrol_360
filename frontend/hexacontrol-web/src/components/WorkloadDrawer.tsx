import { useEffect, useMemo, useState } from 'react'
import type { CSSProperties } from 'react'
import type { DetailBreakdown, DetailTable, Finding, FindingStatus, WorkloadPosture } from '../api/types'
import { useWorkloadFindings } from '../api/hooks'
import { QueryBoundary } from './QueryBoundary'

const ORDER: FindingStatus[] = ['Critical', 'Attention', 'Unavailable', 'Info', 'Healthy', 'Sample']
const statusOf = (f: Finding): FindingStatus => f.status ?? 'Info'

/** Inline detail panel shown under the area cards: no overlay, the overview stays visible and comparable. */
export interface FocusRequest { id: string; seq: number }

/**
 * scoreNote: when given, replaces the score block (a workload that is not scored or not assessed must not show a number).
 * focus: expand this finding, scroll to it and move keyboard focus to it. A new seq repeats the request.
 */
export function WorkloadDrawer({ workload, areaName, onClose, scoreNote, focus }: {
  workload: WorkloadPosture | null; areaName?: string; onClose: () => void; scoreNote?: string | null; focus?: FocusRequest | null
}) {
  const findings = useWorkloadFindings(workload?.workload)
  if (!workload) return null
  return (
    <section
      className="detail-panel"
      id="workload-detail"
      aria-labelledby="detail-title"
      style={{ '--accent': workload.color } as CSSProperties}
    >
      <div className="dw-top">
        <div>
          <p className="eyebrow">DETAIL · {workload.label.toUpperCase()}</p>
          <h2 id="detail-title">{areaName ?? workload.label}: what we found</h2>
        </div>
        <button type="button" className="btn" onClick={onClose}>Close ✕</button>
      </div>
      {scoreNote
        ? <div className="dw-score"><div className="dw-score-bar"><b>{scoreNote}</b></div></div>
        : (
          <div className="dw-score">
            <div className="dw-score-num" style={{ color: workload.color }}>{workload.score}%</div>
            <div className="dw-score-bar">
              <div className="bar" aria-hidden="true"><i style={{ width: `${workload.score}%`, background: workload.color }} /></div>
              <div className="meta">Share of recommended controls in place · {workload.improvements} improvements identified</div>
            </div>
          </div>
        )}
      <QueryBoundary query={findings}>
        {list => <FindingList key={workload.workload} list={list} focus={focus ?? null} />}
      </QueryBoundary>
    </section>
  )
}

/** "Updated 21 Dec 2026, 7:36 PM (12 minutes ago)." Friendly, not an API timestamp. */
function freshness(iso?: string | null): string {
  const d = iso ? new Date(iso) : null
  if (!d || Number.isNaN(d.getTime())) return 'Just updated.'
  const mins = Math.max(0, Math.round((Date.now() - d.getTime()) / 60000))
  const ago = mins < 1 ? 'just now' : mins < 60 ? `${mins} min ago` : mins < 1440 ? `${Math.round(mins / 60)} hr ago` : `${Math.round(mins / 1440)} days ago`
  const when = d.toLocaleString(undefined, { day: 'numeric', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit' })
  return `Last updated ${when} (${ago}).`
}

function FindingList({ list, focus }: { list: Finding[]; focus: FocusRequest | null }) {
  const [filter, setFilter] = useState<FindingStatus | 'all'>('all')
  const sorted = useMemo(
    () => [...list].sort((a, b) => ORDER.indexOf(statusOf(a)) - ORDER.indexOf(statusOf(b))),
    [list],
  )
  const counts = useMemo(() => {
    const c = new Map<FindingStatus, number>()
    for (const f of list) c.set(statusOf(f), (c.get(statusOf(f)) ?? 0) + 1)
    return c
  }, [list])
  const [open, setOpen] = useState<Set<string>>(() => new Set(focus ? [focus.id] : sorted[0] ? [sorted[0].findingId] : []))

  // A review request: show the finding whatever the filter, expand it, scroll to it and put focus on its header.
  useEffect(() => {
    if (!focus) return
    setFilter('all')
    setOpen(s => new Set(s).add(focus.id))
    const t = setTimeout(() => {
      const el = document.getElementById(`fh-${focus.id}`)
      el?.scrollIntoView?.({ behavior: 'smooth', block: 'center' })
      el?.focus()
    }, 0)
    return () => clearTimeout(t)
  }, [focus])

  if (list.length === 0) {
    return <div className="dw-empty"><b>No findings returned for this workload.</b><div className="meta">Check the connector on the Onboarding page.</div></div>
  }

  const shown = filter === 'all' ? sorted : sorted.filter(f => statusOf(f) === filter)
  const collectedAt = list.find(f => f.collectedAt)?.collectedAt
  const isSample = list.every(f => statusOf(f) === 'Sample')
  const toggle = (id: string) => setOpen(s => { const n = new Set(s); if (n.has(id)) n.delete(id); else n.add(id); return n })
  const allOpen = shown.length > 0 && shown.every(f => open.has(f.findingId))

  return (
    <>
      <div className={`dw-banner ${isSample ? 'sample' : 'live'}`}>
        <b>{isSample ? 'Example data' : 'Real data from your Microsoft 365'}</b>
        <span>
          {isSample
            ? 'This area is not connected yet, so the numbers are examples, not your real figures.'
            : `${freshness(collectedAt)} View-only: this tool reads your settings and never changes anything.`}
        </span>
      </div>

      <div className="dw-filters" role="group" aria-label="Filter findings by status">
        <button type="button" className="dw-chip" aria-pressed={filter === 'all'} onClick={() => setFilter('all')}>All · {list.length}</button>
        {ORDER.filter(s => counts.has(s)).map(s => (
          <button key={s} type="button" className={`dw-chip st-${s.toLowerCase()}`} aria-pressed={filter === s} onClick={() => setFilter(s)}>
            {s} · {counts.get(s)}
          </button>
        ))}
        <button
          type="button" className="dw-link"
          onClick={() => setOpen(allOpen ? new Set() : new Set(shown.map(f => f.findingId)))}
        >{allOpen ? 'Collapse all' : 'Expand all'}</button>
      </div>

      <div className="dw-list">
        {shown.map(f => <FindingCard key={f.findingId} f={f} open={open.has(f.findingId)} onToggle={() => toggle(f.findingId)} />)}
      </div>
    </>
  )
}

function FindingCard({ f, open, onToggle }: { f: Finding; open: boolean; onToggle: () => void }) {
  const status = statusOf(f)
  const d = f.detail
  const guidance = [
    ['Best practice', f.recommendedState], ['Affected scope', f.affectedScope],
    ['Business impact', f.businessImpact], ['Next step', f.nextAction],
  ].filter((g): g is [string, string] => !!g[1])
  const hasBody = guidance.length > 0 || !!d?.metrics?.length || !!d?.breakdowns?.length || !!d?.tables?.length
  const bodyId = `fd-${f.findingId}`

  return (
    <article className={`dw-card st-${status.toLowerCase()}`}>
      <button type="button" className="dw-head" id={`fh-${f.findingId}`} aria-expanded={open} aria-controls={bodyId} onClick={onToggle}>
        <span className={`dw-pill st-${status.toLowerCase()}`}>{status}</span>
        <span className="dw-title">{f.currentState}</span>
        <span className="dw-chev" aria-hidden="true">{open ? '▾' : '▸'}</span>
      </button>
      {open && (
        <div className="dw-body" id={bodyId}>
          {!hasBody && <p className="muted">Detail for this finding is not yet authored. Only the current state is available.</p>}

          {!!d?.metrics?.length && (
            <dl className="dw-metrics">
              {d.metrics.map(m => (
                <div key={m.label} className={m.tone ? `tone-${m.tone}` : undefined}>
                  <dd>{m.value}</dd><dt>{m.label}</dt>
                </div>
              ))}
            </dl>
          )}

          {guidance.length > 0 && (
            <div className="dw-guidance">
              {guidance.map(([k, v]) => <div key={k}><span>{k}</span><p>{v}</p></div>)}
            </div>
          )}

          {!!d?.breakdowns?.some(b => b.items.length) && (
            <div className="dw-breakdowns">
              {d.breakdowns.filter(b => b.items.length > 0).map(b => <Breakdown key={b.title} b={b} />)}
            </div>
          )}

          {d?.tables?.map(t => <Table key={t.title} t={t} />)}

          <div className="dw-foot">
            <span>Source: {f.source ?? 'Not recorded'}</span>
            <span>{f.controlId}</span>
          </div>
        </div>
      )}
    </article>
  )
}

function Breakdown({ b }: { b: DetailBreakdown }) {
  const total = b.items.reduce((n, i) => n + i.count, 0)
  return (
    <section className="dw-bd" aria-label={b.title}>
      <h3>{b.title}</h3>
      {b.items.map(i => (
        <div className="dw-bd-row" key={i.label}>
          <span>{i.label}</span>
          <div className="bar" aria-hidden="true">
            <i className={i.tone ? `tone-${i.tone}` : 'tone-accent'} style={{ width: `${total ? Math.max(3, (100 * i.count) / total) : 0}%` }} />
          </div>
          <b>{i.count.toLocaleString()}</b>
        </div>
      ))}
      {b.note && <p className="meta">{b.note}</p>}
    </section>
  )
}

function Table({ t }: { t: DetailTable }) {
  return (
    <section className="dw-table" aria-label={t.title}>
      <h3>{t.title}</h3>
      <div className="tablewrap">
        <table className="table">
          <thead><tr>{t.columns.map(c => <th key={c} scope="col">{c}</th>)}</tr></thead>
          <tbody>{t.rows.map((r, i) => <tr key={i}>{r.map((c, j) => <td key={j}>{c}</td>)}</tr>)}</tbody>
        </table>
      </div>
      {t.note && <p className="meta">{t.note}</p>}
    </section>
  )
}
