import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { useQueries } from '@tanstack/react-query'
import { api, USE_MOCK } from '../api/client'
import { usePlan, usePosture } from '../api/hooks'
import type { Finding, PlanItem, Workload, WorkloadPosture } from '../api/types'
import { WorkloadDrawer } from '../components/WorkloadDrawer'
import type { FocusRequest } from '../components/WorkloadDrawer'
import { askDestination, NOT_ASSESSED_BASIS, SCORE_BASIS, SCORE_CAPTION, SCORE_EVIDENCE_FINDING, WORKLOAD_NAME, WORKLOAD_ORDER } from '../content/riskPresentation'
import { isAssessed, joinNames, summarise } from './executiveModel'
import type { Risk, Slot, Summary } from './executiveModel'

const SHOWN_RISKS = 3
const SHOWN_STEPS = 2

/** Plain shapes, not Microsoft product logos. */
function Glyph({ w, color }: { w: Workload; color: string }) {
  const p = { width: 36, height: 36, viewBox: '0 0 36 36', 'aria-hidden': true, focusable: false } as const
  switch (w) {
    case 'entra': return <svg {...p}><path d="M18 3 31 18 18 33 5 18Z" fill={color} /></svg>
    case 'defender': return <svg {...p}><path d="M18 3 31 8v9c0 8-5 13-13 16C10 30 5 25 5 17V8Z" fill={color} /></svg>
    case 'intune': return <svg {...p}><rect x="3" y="6" width="26" height="18" rx="2" fill="none" stroke={color} strokeWidth="3" /><rect x="21" y="14" width="10" height="16" rx="2" fill={color} /></svg>
    case 'purview': return <svg {...p}><path d="M2 18C7 9 29 9 34 18 29 27 7 27 2 18Z" fill="none" stroke={color} strokeWidth="3" /><circle cx="18" cy="18" r="5" fill={color} /></svg>
    default: return <svg {...p}><path d="M14 4h8l11 28h-8l-3-8h-9l-3 8H2Z" fill={color} /></svg>
  }
}

function useSlots() {
  const results = useQueries({
    // Same key and request as useWorkloadFindings, so the detail panel reuses this data.
    queries: WORKLOAD_ORDER.map(w => ({ queryKey: ['findings', w], queryFn: () => api.get<Finding[]>(`/posture/${w}`) })),
  })
  const slots: Slot[] = WORKLOAD_ORDER.map((w, i) => {
    const r = results[i]
    return { workload: w, state: r.isError ? 'error' : r.isPending ? 'loading' : 'ready', findings: r.data ?? [] }
  })
  const retryFailed = () => results.forEach(r => { if (r.isError) void r.refetch() })
  return { slots, retryFailed }
}

function Banner({ s, onReview, retry }: { s: Summary; onReview: (r: Risk) => void; retry: () => void }) {
  const top = s.risks[0]
  const partial = s.failed.length > 0
  const names = joinNames(s.assessed.map(w => WORKLOAD_NAME[w]))
  return (
    <section className={`xo-banner${s.risks.length > 0 ? ' has-risks' : ''}`} aria-labelledby="xo-banner-h" aria-busy={s.loading}>
      <h2 id="xo-banner-h" className="sr-only">Risk summary</h2>
      {s.loading ? (
        <div className="xo-banner-wait" role="status">
          <span className="skeleton-row" aria-hidden="true" />
          <span>Checking your workloads…</span>
        </div>
      ) : (
        <>
          {s.assessed.length === 0 ? (
            <div className="xo-banner-main">
              <p className="xo-banner-title">No live assessment yet</p>
              <p className="xo-banner-sub">
                {partial ? 'Some workloads could not be loaded. ' : 'No workload has returned real findings. '}
                <Link to="/onboarding">Check connections</Link>
              </p>
            </div>
          ) : (
            <div className="xo-banner-main">
              <dl className="xo-counts">
                <div><dt className="sr-only">Critical risks</dt><dd><b>{s.critical}</b> critical {s.critical === 1 ? 'risk' : 'risks'}</dd></div>
                <div><dt className="sr-only">High risks</dt><dd className="high"><b>{s.high}</b> high {s.high === 1 ? 'risk' : 'risks'}</dd></div>
              </dl>
              <p className="xo-banner-sub">Findings from {names}</p>
            </div>
          )}
          <div className="xo-cover">
            {s.assessed.length > 0 && <><span>Coverage</span><b>{s.assessed.length} of {WORKLOAD_ORDER.length}</b></>}
            {partial && (
              <span className="xo-partial" role="status">
                Partial: could not load {joinNames(s.failed.map(w => WORKLOAD_NAME[w]))}. <button type="button" onClick={retry}>Retry</button>
              </span>
            )}
          </div>
          {top && (
            <button type="button" className="xo-review" onClick={() => onReview(top)}>
              {top.level === 'Critical' ? 'Review critical risk' : 'Review top risk'} <span aria-hidden="true">→</span>
            </button>
          )}
        </>
      )}
    </section>
  )
}

function Ask() {
  const nav = useNavigate()
  const [text, setText] = useState('')
  const submit = (e: FormEvent) => {
    e.preventDefault()
    const q = text.trim()
    if (!q) return
    const to = askDestination(q)
    // Router state, not the URL: the question can name people or devices.
    if (to === '/advisor') nav(to, { state: { request: { prompt: q }, autorun: true } })
    else nav(to)
  }
  return (
    <form className="xo-ask" onSubmit={submit} aria-labelledby="xo-ask-h">
      <h2 id="xo-ask-h"><span aria-hidden="true">💬 </span>Ask HexaControl 360</h2>
      <input type="text" value={text} onChange={e => setText(e.target.value)} aria-label="Your question" placeholder="What should we fix first this month?" maxLength={500} />
      <button type="submit" className="btn primary">Ask</button>
    </form>
  )
}

function Risks({ s }: { s: Summary }) {
  const shown = s.risks.slice(0, SHOWN_RISKS)
  return (
    <section className="xo-card" aria-labelledby="xo-risks-h">
      <h2 id="xo-risks-h">Top business risks</h2>
      {s.loading ? (
        <div role="status" aria-label="Loading risks"><div className="skeleton xo-sk" /><div className="skeleton xo-sk" /></div>
      ) : s.assessed.length === 0 ? (
        <p className="muted">No live assessment yet. <Link to="/onboarding">Check connections</Link></p>
      ) : shown.length === 0 ? (
        <p>No critical or high findings in {joinNames(s.assessed.map(w => WORKLOAD_NAME[w]))}.</p>
      ) : (
        <>
          <ul className="xo-risks">
            {shown.map(r => (
              <li key={`${r.workload}-${r.findingId}`} className="xo-risk">
                <span className={`xo-badge ${r.level === 'Critical' ? 'crit' : 'high'}`}>{r.level}</span>
                <div className="xo-risk-what"><b>{r.title}</b><span>{r.fact}</span></div>
                <div className="xo-field"><span className="xo-label">Business impact</span><span>{r.impact}</span></div>
                <div className="xo-field"><span className="xo-label">Team owner</span><span>{r.owner}</span></div>
              </li>
            ))}
          </ul>
          {s.risks.length > SHOWN_RISKS && <p className="xo-more"><Link to="/posture">View all {s.risks.length}</Link></p>}
        </>
      )}
    </section>
  )
}

function Steps() {
  const plan = usePlan()
  const group = (items: PlanItem[], bucket: PlanItem['bucket']) =>
    items.filter(i => i.bucket === bucket).sort((a, b) => a.priority - b.priority).slice(0, SHOWN_STEPS)
  return (
    <section className="xo-card" aria-labelledby="xo-steps-h">
      <h2 id="xo-steps-h">Recommended next steps</h2>
      {plan.isPending ? (
        <div role="status" aria-label="Loading next steps"><div className="skeleton xo-sk" /></div>
      ) : plan.isError ? (
        <div className="errbox" role="alert">Could not load the plan. <button type="button" className="btn" onClick={() => void plan.refetch()}>Retry</button></div>
      ) : (
        [['This week', 'Do Now'], ['Next 30 days', '30 days']].map(([title, bucket]) => {
          const list = group(plan.data.items, bucket as PlanItem['bucket'])
          return (
            <div key={bucket}>
              <h3 className="xo-step-h">{title}</h3>
              {list.length === 0 ? <p className="muted xo-none">Nothing scheduled</p> : <ul className="xo-steps">{list.map(i => <li key={i.priority}>{i.title}</li>)}</ul>}
            </div>
          )
        })
      )}
      <div className="xo-actions">
        <Link className="btn primary" to="/plan">View improvement plan</Link>
        <Link className="btn" to="/approval">View approvals</Link>
      </div>
      <p className="xo-note"><span aria-hidden="true">ⓘ </span>Approvals do not deploy changes.</p>
    </section>
  )
}

function Coverage({ slots, posture, selected, onSelect }: {
  slots: Slot[]; posture?: WorkloadPosture[]; selected: Workload | null; onSelect: (w: Workload) => void
}) {
  return (
    <>
      <div className="xo-cov-head">
        <h2>Workload coverage</h2>
        <span className="muted">Trend unavailable until a baseline is collected.</span>
      </div>
      <div className="xo-cov">
        {slots.map(s => {
          const wp = posture?.find(x => x.workload === s.workload)
          const assessed = s.state === 'ready' && isAssessed(s.findings)
          const name = WORKLOAD_NAME[s.workload]
          const color = wp?.color ?? '#1267b3'
          let body: React.ReactNode
          if (s.state === 'loading') body = <span className="xo-status">Loading…</span>
          else if (s.state === 'error') body = <span className="xo-status">Could not load</span>
          else if (!assessed) body = <span className="xo-status">Not assessed</span>
          else if (s.workload === 'purview') body = <span className="xo-status">Live, not scored</span>
          else if (!wp) body = <span className="xo-status">Score unavailable</span>
          else body = <><b className="xo-score">{wp.score}%</b>{SCORE_CAPTION[s.workload] && <span className="xo-cap">{SCORE_CAPTION[s.workload]}</span>}</>
          // The numbers behind the score, in the finding's own words. Never from Sample or Unavailable findings.
          const evidence = assessed
            ? s.findings.find(x => x.findingId === SCORE_EVIDENCE_FINDING[s.workload] && !!x.status && x.status !== 'Sample' && x.status !== 'Unavailable')?.currentState
            : undefined
          const basis = s.state !== 'ready' ? null : assessed ? SCORE_BASIS[s.workload] : NOT_ASSESSED_BASIS
          return (
            <button
              key={s.workload} type="button"
              className={`xo-cov-card${assessed ? '' : ' off'}`}
              aria-pressed={selected === s.workload} aria-controls={selected === s.workload ? 'workload-detail' : undefined} aria-busy={s.state === 'loading'}
              onClick={() => onSelect(s.workload)}
            >
              <Glyph w={s.workload} color={assessed ? color : '#8493a5'} />
              <span className="xo-cov-body"><span className="xo-cov-name">{name}</span>{body}</span>
              {assessed && <span className="xo-live">Live</span>}
              {(basis || evidence) && (
                <span className="xo-whys">
                  {basis && <span className="xo-why">{basis}</span>}
                  {evidence && <span className="xo-why xo-ev">From your data: {evidence}</span>}
                </span>
              )}
            </button>
          )
        })}
      </div>
    </>
  )
}

export function Executive() {
  const posture = usePosture()
  const { slots, retryFailed } = useSlots()
  const [sel, setSel] = useState<{ workload: Workload; focus: FocusRequest | null } | null>(null)
  const [seq, setSeq] = useState(0)
  const s = summarise(slots)

  useEffect(() => {
    if (sel) document.getElementById('workload-detail')?.scrollIntoView?.({ behavior: 'smooth', block: 'nearest' })
  }, [sel?.workload])

  const review = (r: Risk) => { setSeq(n => n + 1); setSel({ workload: r.workload, focus: { id: r.findingId, seq: seq + 1 } }) }
  const select = (w: Workload) => setSel(cur => (cur?.workload === w ? null : { workload: w, focus: null }))

  const selSlot = sel ? slots.find(x => x.workload === sel.workload) : undefined
  const selPosture = sel ? posture.data?.workloads.find(x => x.workload === sel.workload) : undefined
  const selAssessed = !!selSlot && selSlot.state === 'ready' && isAssessed(selSlot.findings)
  // Never show a number for a workload that is not assessed, that has no score (Purview), or whose score did not load.
  const scoreNote = !sel ? null
    : selSlot?.state === 'error' ? 'Could not load'
    : !selAssessed ? 'Not assessed'
    : sel.workload === 'purview' ? 'Live, not scored'
    : !selPosture ? 'Score unavailable' : null
  const fallback: WorkloadPosture | null = sel
    ? { workload: sel.workload, label: WORKLOAD_NAME[sel.workload], score: 0, improvements: 0, color: '#1267b3', facts: [] }
    : null

  return (
    <div className="xo">
      <header className="xo-head">
        <div>
          <h1>Executive overview {USE_MOCK && <span className="xo-preview">Design preview</span>}</h1>
          <p className="xo-sub">Microsoft security posture and decisions</p>
        </div>
        <p className="xo-pill" role="status">
          Read-only · {s.loading ? 'checking workloads…' : `${s.assessed.length} of ${WORKLOAD_ORDER.length} workloads assessed${s.failed.length ? ' (partial)' : ''}`}
        </p>
      </header>

      <Banner s={s} onReview={review} retry={retryFailed} />
      <Ask />

      <div className="xo-two">
        <Risks s={s} />
        <Steps />
      </div>

      <Coverage slots={slots} posture={posture.data?.workloads} selected={sel?.workload ?? null} onSelect={select} />
      {sel && (selPosture ?? fallback) && (
        <WorkloadDrawer
          workload={selPosture ?? fallback}
          areaName={WORKLOAD_NAME[sel.workload]}
          onClose={() => setSel(null)}
          scoreNote={scoreNote}
          focus={sel.focus}
        />
      )}
    </div>
  )
}
