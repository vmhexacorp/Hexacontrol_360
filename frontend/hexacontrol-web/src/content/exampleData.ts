import type { ScopeOption, WorkloadPosture } from '../api/types'

/**
 * Live mode still returns seeded numbers for anything it could not read. These helpers keep that seed data from
 * passing as real. Everything is derived from the API response; nothing here is a number.
 */

/** The server appends "Sample data: no live data for this workload" to a workload it could not read. */
export const isExampleWorkload = (w: WorkloadPosture) => w.facts.some(f => /^sample data/i.test(f))

/** Purview is live but has no approved scoring method: the API still sends the seeded score, so it is never shown. */
export const hasScore = (w: WorkloadPosture) => !isExampleWorkload(w) && w.workload !== 'purview'

/** Improvement total over real areas only. The server's own total also adds the seeded counts of unconnected areas. */
export function liveGaps(workloads: WorkloadPosture[], serverTotal: number): number {
  return workloads.some(isExampleWorkload)
    ? workloads.filter(w => !isExampleWorkload(w)).reduce((n, w) => n + w.improvements, 0)
    : serverTotal
}

/**
 * In a live tenant, offer only groups whose size was counted ("(live)"). If none were, the server sent seed sizes
 * without a marker, so keep the list usable but mark every entry as an example.
 */
export function liveScopes(scopes: ScopeOption[], live: boolean): ScopeOption[] {
  if (!live) return scopes
  const counted = scopes.filter(s => /\(live\)/i.test(s.label))
  return counted.length > 0 ? counted : scopes.map(s => ({ ...s, label: `${s.label} (sample: group sizes not read)` }))
}
