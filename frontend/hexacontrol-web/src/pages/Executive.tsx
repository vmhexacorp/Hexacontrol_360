import { Link } from 'react-router-dom'
import { usePlan, usePosture } from '../api/hooks'
import type { Bucket, PlanItem, Posture } from '../api/types'
import { QueryBoundary } from '../components/QueryBoundary'
import { WorkloadGrid } from '../components/WorkloadGrid'

const BUCKETS: { id: Bucket; label: string; hint: string }[] = [
  { id: 'Do Now', label: 'Do now', hint: 'Start this week' },
  { id: '30 days', label: 'Within 30 days', hint: 'Plan and resource' },
  { id: '60 days', label: 'Within 60 days', hint: 'Schedule' },
  { id: '90 days', label: 'Within 90 days', hint: 'Roadmap' },
]

function verdict(score: number) {
  if (score >= 80) return { cls: 'good', word: 'Strong', line: 'Most recommended protections are in place. Keep monitoring.' }
  if (score >= 60) return { cls: 'fair', word: 'Fair', line: 'Good foundations, but there are clear gaps an attacker could use.' }
  return { cls: 'poor', word: 'At risk', line: 'Important protections are missing. Action is needed now.' }
}

function Verdict({ p }: { p: Posture }) {
  const v = verdict(p.overallScore)
  const critical = p.priorities.filter(x => x.severity === 'Critical').length
  const high = p.priorities.filter(x => x.severity === 'High').length
  const open = p.workloads.reduce((n, w) => n + w.improvements, 0)
  const ranked = [...p.workloads].sort((a, b) => a.score - b.score)
  const weakest = ranked[0]
  const strongest = ranked[ranked.length - 1]
  return (
    <section className={`verdict ${v.cls}`} aria-label="Security verdict">
      <div className="verdict-main">
        <p className="eyebrow">SECURITY POSTURE · EXECUTIVE SUMMARY</p>
        <h1>Overall security is <span className="verdict-word">{v.word}</span></h1>
        <p className="verdict-line">{v.line}</p>
        <p className="verdict-ask">
          {critical + high > 0
            ? <>We need your decision on <b>{critical + high} priority {critical + high === 1 ? 'risk' : 'risks'}</b>{critical > 0 && <> ({critical} critical)</>}. Start with <b>{weakest?.label}</b>, the least protected area.</>
            : <>No critical risks are open. Focus on <b>{weakest?.label}</b>, the least protected area.</>}
        </p>
        <div className="verdict-actions">
          <Link className="btn primary" to="/plan">Review the action plan</Link>{' '}
          <Link className="btn" to="/approval">Go to approvals</Link>
        </div>
      </div>
      <div className="verdict-score" role="img" aria-label={`Overall score ${p.overallScore} out of 100`}>
        <b>{p.overallScore}</b>
        <span>out of 100</span>
        <small>Share of recommended security controls in place, across all five areas</small>
      </div>
      <dl className="kpis">
        <div className="kpi bad"><dt>Critical risks</dt><dd>{critical}</dd><dd className="kpi-note">Could lead to a breach. Decide now.</dd></div>
        <div className="kpi warn"><dt>High risks</dt><dd>{high}</dd><dd className="kpi-note">Fix within 30 days.</dd></div>
        <div className="kpi"><dt>Open improvements</dt><dd>{open}</dd><dd className="kpi-note">Actions that raise the score.</dd></div>
        <div className="kpi ok"><dt>Best protected</dt><dd className="kpi-text">{strongest?.label}</dd><dd className="kpi-note">{strongest?.score}% in place</dd></div>
      </dl>
    </section>
  )
}

function Risks({ p }: { p: Posture }) {
  return (
    <div className="panel">
      <h2>Top risks to the business</h2>
      <p className="muted" style={{ marginTop: 0 }}>The issues most likely to cause real damage, most serious first.</p>
      {p.priorities.length === 0 && <p>No priority risks are open.</p>}
      <ol className="risk-list">
        {p.priorities.map(x => (
          <li key={x.title}>
            <span className={`sev ${x.severity === 'Critical' ? 'bad' : 'warn'}`}>{x.severity}</span>
            <div><b>{x.title}</b><span>{x.detail}</span></div>
          </li>
        ))}
      </ol>
    </div>
  )
}

function Roadmap({ items }: { items: PlanItem[] }) {
  return (
    <div className="panel">
      <h2>Recommended action roadmap</h2>
      <p className="muted" style={{ marginTop: 0 }}>What to do and when. Nothing is changed until a person approves it.</p>
      <div className="road">
        {BUCKETS.map(b => {
          const list = items.filter(i => i.bucket === b.id).sort((x, y) => x.priority - y.priority)
          return (
            <div className="road-col" key={b.id}>
              <div className="road-head"><b>{b.label}</b><span>{list.length} {list.length === 1 ? 'action' : 'actions'}</span></div>
              <small>{b.hint}</small>
              <ul>
                {list.slice(0, 3).map(i => (
                  <li key={i.priority}><span className={`dot ${i.tone}`} aria-hidden="true" />{i.title}<em>Effort: {i.effort}</em></li>
                ))}
                {list.length > 3 && <li className="more">+ {list.length - 3} more</li>}
                {list.length === 0 && <li className="more">Nothing scheduled</li>}
              </ul>
            </div>
          )
        })}
      </div>
    </div>
  )
}

export function Executive() {
  const posture = usePosture()
  const plan = usePlan()
  return (
    <QueryBoundary query={posture} label="Loading your security posture…">
      {p => {
        const byWeakest = [...p.workloads].sort((a, b) => a.score - b.score)
        return (
          <>
            <Verdict p={p} />
            <section className="two exec-two" aria-label="Risks and roadmap">
              <Risks p={p} />
              <QueryBoundary query={plan} compact label="Loading roadmap…">
                {pl => <Roadmap items={pl.items} />}
              </QueryBoundary>
            </section>
            <h2 className="section-title">Where we stand, area by area <span className="muted">(weakest first, click any card for detail)</span></h2>
            <WorkloadGrid workloads={byWeakest} />
          </>
        )
      }}
    </QueryBoundary>
  )
}
