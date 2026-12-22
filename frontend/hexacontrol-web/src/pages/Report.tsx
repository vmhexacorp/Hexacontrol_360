import { usePlan, usePosture, useTenant } from '../api/hooks'
import { QueryBoundary } from '../components/QueryBoundary'
import { useCan } from '../auth/roles'

/** Print-ready executive report composed from API data (see print.css). */
export function Report() {
  const posture = usePosture()
  const plan = usePlan()
  const can = useCan()
  const live = useTenant().data?.syntheticData === false
  return (
    <>
      <section className="hero">
        <div>
          <h1>Executive report</h1>
          <p>{live ? 'Live read-only data (Entra, Intune, Defender); other workloads are labelled samples.' : 'Synthetic data.'} Recommendations only; admin review required.</p>
        </div>
        {can.exportReport && <button className="btn primary" onClick={() => window.print()}>Print report</button>}
      </section>
      <QueryBoundary query={posture}>
        {p => (
          <>
            <section className="panel" style={{ marginTop: 14 }}>
              <h2>Posture scorecard</h2>
              <div className="score">{p.overallScore}<small>Overall posture / 100 · {p.prioritizedGaps} prioritized gaps</small></div>
              <div className="tablewrap">
                <table className="table">
                  <thead><tr><th>Workload</th><th>Score</th><th>Improvements</th></tr></thead>
                  <tbody>{p.workloads.map(w => <tr key={w.workload}><td>{w.label}</td><td>{w.score}%</td><td>{w.improvements}</td></tr>)}</tbody>
                </table>
              </div>
            </section>
            <section className="panel" style={{ marginTop: 14 }}>
              <h2>Priority improvements</h2>
              {p.priorities.map(x => (
                <div className="finding" key={x.title}>
                  <div><b>{x.title}</b><div className="meta">{x.detail}</div></div>
                  <span className="pill">{x.severity}</span>
                </div>
              ))}
            </section>
          </>
        )}
      </QueryBoundary>
      <QueryBoundary query={plan}>
        {pl => (
          <section className="panel" style={{ marginTop: 14 }}>
            <h2>Roadmap</h2>
            <div className="tablewrap">
              <table className="table">
                <thead><tr><th>Priority</th><th>Improvement</th><th>Risk</th><th>Effort</th><th>Status</th><th>When</th></tr></thead>
                <tbody>
                  {pl.items.map(i => (
                    <tr key={i.priority}><td>{i.priority}</td><td>{i.title}</td><td className={i.tone}>{i.risk}</td><td>{i.effort}</td><td>{i.status}</td><td>{i.bucket}</td></tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        )}
      </QueryBoundary>
    </>
  )
}
