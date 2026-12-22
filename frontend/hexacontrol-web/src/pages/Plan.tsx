import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useGeneratePlan, usePlan } from '../api/hooks'
import type { Bucket, PlanItem } from '../api/types'
import { QueryBoundary } from '../components/QueryBoundary'
import { useCan } from '../auth/roles'

const BUCKETS: { id: Bucket; title: string; hint: string }[] = [
  { id: 'Do Now', title: 'Do now', hint: 'Highest risk. Start this week.' },
  { id: '30 days', title: 'Within 30 days', hint: 'Plan and assign an owner.' },
  { id: '60 days', title: 'Within 60 days', hint: 'Needs design or preparation first.' },
  { id: '90 days', title: 'Within 90 days', hint: 'Lower risk. Schedule it.' },
]

// Why each kind of item matters, in business terms. Matched on the title; unknown items get a generic line.
const WHY: [RegExp, string][] = [
  [/mfa.*privileged|privileged.*mfa/i, 'Administrator accounts can change everything. Without strong sign-in, one stolen password can mean a full takeover.'],
  [/incident/i, 'Open attacks that nobody has reviewed. The longer they sit, the more damage they can do.'],
  [/conditional access.*not enforced|not enforced/i, 'These sign-in rules exist but are only watching, so they are not protecting anyone yet.'],
  [/non-?compliant device/i, 'Company devices that break your security rules, for example missing updates or encryption. They are easier to attack.'],
  [/onboard.*defender|defender.*onboard/i, 'These devices are invisible to threat detection. An attack on them would go unnoticed.'],
  [/pim|directory role/i, 'Too many people have permanent powerful access. Giving it only when needed limits the damage from a stolen account.'],
  [/stale device/i, 'Old devices still registered can be used to get in, and they hide the true device count.'],
  [/guest/i, 'Outside people who still have access but no longer need it.'],
  [/legacy auth/i, 'An old sign-in method that bypasses strong sign-in. Attackers look for it first.'],
]
const why = (t: string) => WHY.find(([re]) => re.test(t))?.[1] ?? 'A gap found in your Microsoft 365 that raises the chance or impact of an attack.'

// Which advisor scenario can plan the fix for a finding. Prompts reuse the catalogue objectives, so the advisor recognises them.
// Findings with no matching scenario (for example incident triage) get no link rather than a wrong one.
const FIX: [RegExp, string][] = [
  [/mfa.*privileged|privileged.*mfa|\bpim\b|directory role/i, 'Secure privileged administrators using phishing-resistant authentication'],
  [/legacy auth/i, 'Block legacy authentication and require MFA for all users'],
  [/non-?compliant device|stale device/i, 'Require compliant devices for access to Microsoft 365'],
  [/guest/i, 'Review and clean up guest and inactive account access'],
]
const fixPrompt = (t: string) => FIX.find(([re]) => re.test(t))?.[1]

const STATUS: Record<string, string> = {
  Ready: 'Can start now',
  Prerequisites: 'Fix something first',
  Design: 'Needs planning first',
}
const statusText = (s: string) => STATUS[s] ?? s
const riskClass = (r: string) => r.toLowerCase()
const RISKS = ['Critical', 'High', 'Medium', 'Low']

function Summary({ items }: { items: PlanItem[] }) {
  const count = (r: string) => items.filter(i => i.risk === r).length
  const ready = items.filter(i => i.status === 'Ready').length
  const blocked = items.filter(i => i.status !== 'Ready').length
  const top = items[0]
  return (
    <section className="panel" style={{ marginTop: 14 }} aria-label="Plan summary">
      <h2>{items.length} improvements found{count('Critical') > 0 ? `, ${count('Critical')} critical` : ''}</h2>
      <dl className="plan-kpis">
        {RISKS.filter(r => count(r) > 0).map(r => (
          <div key={r} className="plan-kpi"><dt>{r} risk</dt><dd className={`score ${riskClass(r) === 'medium' ? 'warn' : riskClass(r) === 'low' ? 'ok' : 'bad'}`}>{count(r)}</dd></div>
        ))}
        <div className="plan-kpi"><dt>Can start now</dt><dd className="score ok">{ready}</dd></div>
        <div className="plan-kpi"><dt>Need preparation</dt><dd className="score warn">{blocked}</dd></div>
      </dl>
      {top && (
        <p><b>Start here:</b> {top.title}. {why(top.title)} Estimated effort: {top.effort}.</p>
      )}
    </section>
  )
}

function Card({ i }: { i: PlanItem }) {
  return (
    <li className={`plan-card ${riskClass(i.risk)}`}>
      <div className="plan-head">
        <span className="plan-num" aria-label={`Priority ${i.priority}`}>{i.priority}</span>
        <b>{i.title}</b>
        <span className={`pill ${i.tone}`}>{i.risk} risk</span>
      </div>
      <p className="muted"><b>Why it matters:</b> {why(i.title)}</p>
      <p className="plan-meta">
        <span><b>Effort:</b> {i.effort}</span>
        <span><b>Status:</b> {statusText(i.status)}</span>
        {i.status === 'Ready' && fixPrompt(i.title) && (
          <Link to="/advisor" state={{ request: { prompt: fixPrompt(i.title) }, autorun: true }}>Plan the fix with the advisor →</Link>
        )}
      </p>
    </li>
  )
}

export function Plan() {
  const q = usePlan()
  const gen = useGeneratePlan()
  const can = useCan()
  const [risk, setRisk] = useState<string | null>(null)
  return (
    <>
      <section className="hero">
        <div>
          <h1>What to fix first, and in what order</h1>
          <p>Every problem we found in your Microsoft 365, ranked by how dangerous it is. Work from the top. Nothing here changes your tenant.</p>
        </div>
        <div>
          <button className="btn primary" disabled={gen.isPending} onClick={() => gen.mutate()}>Build a week-by-week plan</button>{' '}
          {can.exportReport && <Link className="btn" to="/report">Print report</Link>}
        </div>
      </section>
      <QueryBoundary query={q}>
        {plan => {
          const shown = plan.items.filter(i => !risk || i.risk === risk)
          return (
            <>
              <Summary items={plan.items} />

              <div className="plan-filter" role="group" aria-label="Filter by risk">
                <span className="muted">Show:</span>
                <button type="button" className="btn" aria-pressed={risk === null} onClick={() => setRisk(null)}>All</button>
                {RISKS.filter(r => plan.items.some(i => i.risk === r)).map(r => (
                  <button key={r} type="button" className="btn" aria-pressed={risk === r} onClick={() => setRisk(r)}>{r}</button>
                ))}
              </div>

              {BUCKETS.map(b => {
                const items = shown.filter(i => i.bucket === b.id)
                if (items.length === 0) return null
                return (
                  <section className="panel" style={{ marginTop: 14 }} key={b.id} aria-label={b.title}>
                    <h2>{b.title} <span className="muted">· {b.hint}</span></h2>
                    <ul className="plan-list">{items.map(i => <Card key={i.priority} i={i} />)}</ul>
                  </section>
                )
              })}
              {shown.length === 0 && <p className="muted">Nothing at this risk level.</p>}

              <div aria-live="polite">
                {plan.timeline && (
                  <section className="panel" style={{ marginTop: 14 }}>
                    <h2>Your first 30 days, week by week</h2>
                    <div className="timeline" aria-label="30-day plan">
                      {plan.timeline.map(w => (
                        <div className="tl" key={w.week}><b>Week {w.week} · {w.name}</b><p className="muted">{w.detail}</p></div>
                      ))}
                    </div>
                  </section>
                )}
              </div>
            </>
          )
        }}
      </QueryBoundary>
    </>
  )
}
