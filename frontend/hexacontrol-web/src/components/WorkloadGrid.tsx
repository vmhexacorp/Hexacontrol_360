import { useEffect, useState } from 'react'
import type { WorkloadPosture } from '../api/types'
import { WorkloadDrawer } from './WorkloadDrawer'
import { hasScore, isExampleWorkload } from '../content/exampleData'

// Business-language name and meaning of each Microsoft product, for non-technical readers.
const AREA: Record<string, { name: string; question: string }> = {
  entra: { name: 'Who can get in', question: 'Are only the right people signing in, and are admin accounts protected? (Microsoft Entra)' },
  intune: { name: 'Company devices', question: 'Are laptops and phones secured, updated and encrypted? (Microsoft Intune)' },
  defender: { name: 'Attack detection & response', question: 'Would we spot and stop an attack quickly? (Microsoft Defender)' },
  purview: { name: 'Sensitive data protection', question: 'Is confidential data labelled and kept from leaking? (Microsoft Purview)' },
  azure: { name: 'Cloud infrastructure', question: 'Are our cloud servers and services securely configured? (Microsoft Azure)' },
}

function rating(score: number) {
  if (score >= 80) return { text: 'Strong', cls: 'good' }
  if (score >= 60) return { text: 'Fair', cls: 'fair' }
  return { text: 'Needs attention', cls: 'poor' }
}

export function WorkloadGrid({ workloads }: { workloads: WorkloadPosture[] }) {
  const [openId, setOpenId] = useState<string | null>(null)
  const open = workloads.find(w => w.workload === openId) ?? null

  // Bring the panel into view when it opens, so the click visibly "does something".
  useEffect(() => {
    if (openId) document.getElementById('workload-detail')?.scrollIntoView?.({ behavior: 'smooth', block: 'nearest' })
  }, [openId])
  return (
    <>
      <p className="score-legend">
        <b>How to read this:</b> each percentage is the share of recommended security controls already in place
        (100% = fully protected).{' '}
        <span className="chip good">80%+ Strong</span>{' '}
        <span className="chip fair">60–79% Fair</span>{' '}
        <span className="chip poor">Below 60% Needs attention</span>
      </p>
      <section className="grid" aria-label="Security areas">
        {workloads.map(w => {
          const example = isExampleWorkload(w)
          const scored = hasScore(w)
          const r = scored ? rating(w.score) : { text: example ? 'Example data' : 'Live, not scored', cls: 'none' }
          const a = AREA[w.workload]
          return (
            <button key={w.workload} type="button" className={`card area ${r.cls}`} aria-pressed={openId === w.workload} aria-controls="workload-detail"
              onClick={() => setOpenId(openId === w.workload ? null : w.workload)}>
              <h3>{a?.name ?? w.label}</h3>
              <div className="product">{w.label}</div>
              {scored
                ? <div className="big" style={{ color: w.color }}>{w.score}%</div>
                : <div className="big none">{example ? 'Not connected' : 'No score yet'}</div>}
              <span className={`chip ${r.cls}`}>{r.text}</span>
              {scored && <div className="bar" aria-hidden="true"><i style={{ width: `${w.score}%`, background: w.color }} /></div>}
              {a && <p className="meaning">{a.question}</p>}
              {example
                ? <p className="keyfact">Not connected to live data yet, so there are no real findings here.</p>
                : w.facts[0] && <p className="keyfact"><b>Key finding:</b> {w.facts[0]}</p>}
              <span className="more">{openId === w.workload ? 'Hide details ▲' : example ? 'View details ▼' : `View details (${w.improvements} improvements) ▼`}</span>
            </button>
          )
        })}
      </section>
      <WorkloadDrawer
        workload={open} areaName={open ? AREA[open.workload]?.name : undefined} onClose={() => setOpenId(null)}
        scoreNote={open && !hasScore(open) ? (isExampleWorkload(open) ? 'Example data: this area is not connected yet' : 'Live, not scored') : null}
      />
    </>
  )
}
