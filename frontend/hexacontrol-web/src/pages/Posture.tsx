import { useConflicts, usePosture } from '../api/hooks'
import { QueryBoundary } from '../components/QueryBoundary'
import { WorkloadGrid } from '../components/WorkloadGrid'
import { liveGaps } from '../content/exampleData'

export function Posture() {
  const posture = usePosture()
  const conflicts = useConflicts()
  return (
    <>
      <section className="hero">
        <div>
          <h1>Unified posture and drill-down</h1>
          <p>Click a workload for findings, affected scope and suggested action.</p>
        </div>
        <QueryBoundary query={posture}>
          {p => <div className="score">{liveGaps(p.workloads, p.prioritizedGaps)}<small>Prioritized gaps</small></div>}
        </QueryBoundary>
      </section>
      <QueryBoundary query={posture}>{p => <WorkloadGrid workloads={p.workloads} />}</QueryBoundary>
      <section className="panel" style={{ marginTop: 14 }}>
        <h2>Cross-workload conflicts</h2>
        <QueryBoundary query={conflicts}>
          {rows => (
            rows.length === 0 ? <p className="muted">No cross-workload conflicts detected from the collected data.</p> :
            <div className="tablewrap">
              <table className="table">
                <thead><tr><th>Control</th><th>Observed state</th><th>Conflict</th><th>Recommendation</th></tr></thead>
                <tbody>
                  {rows.map((c, i) => (
                    <tr key={`${c.control}-${i}`}>
                      <td>{c.control}</td><td>{c.observed}</td>
                      <td className={c.tone}>{c.conflict}</td>
                      <td>{c.recommendation}</td>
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
