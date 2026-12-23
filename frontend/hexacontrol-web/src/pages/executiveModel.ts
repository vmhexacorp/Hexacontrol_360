import type { Finding, FindingStatus, Workload } from '../api/types'
import { riskOwner, riskTitle, WORKLOAD_ORDER } from '../content/riskPresentation'

/** One workload's findings request, as the page sees it. */
export interface Slot {
  workload: Workload
  state: 'loading' | 'error' | 'ready'
  findings: Finding[]
}

export interface Risk {
  workload: Workload
  findingId: string
  level: 'Critical' | 'High'
  title: string
  fact: string
  impact: string
  owner: string
}

const ASSESSED: FindingStatus[] = ['Healthy', 'Attention', 'Critical']

/** Assessed = at least one real verdict. Sample, Info and Unavailable findings are not an assessment. */
export const isAssessed = (findings: Finding[]) => findings.some(f => !!f.status && ASSESSED.includes(f.status))

export interface Summary {
  loading: boolean
  failed: Workload[]
  assessed: Workload[]
  risks: Risk[]
  critical: number
  high: number
}

export function summarise(slots: Slot[]): Summary {
  const ordered = WORKLOAD_ORDER.map(w => slots.find(s => s.workload === w)).filter((s): s is Slot => !!s)
  const assessedSlots = ordered.filter(s => s.state === 'ready' && isAssessed(s.findings))
  const risks: Risk[] = []
  for (const s of assessedSlots) {
    for (const f of s.findings) {
      if (f.status !== 'Critical' && f.status !== 'Attention') continue
      risks.push({
        workload: s.workload,
        findingId: f.findingId,
        level: f.status === 'Critical' ? 'Critical' : 'High',
        title: riskTitle(s.workload, f.findingId),
        fact: f.currentState,
        impact: f.businessImpact?.trim() || 'Not yet described',
        owner: riskOwner(s.workload),
      })
    }
  }
  // Array.sort is stable: workload order and finding order are kept inside each level.
  risks.sort((a, b) => (a.level === b.level ? 0 : a.level === 'Critical' ? -1 : 1))
  return {
    loading: ordered.some(s => s.state === 'loading'),
    failed: ordered.filter(s => s.state === 'error').map(s => s.workload),
    assessed: assessedSlots.map(s => s.workload),
    risks,
    critical: risks.filter(r => r.level === 'Critical').length,
    high: risks.filter(r => r.level === 'High').length,
  }
}

/** "Entra", "Entra and Intune", "Entra, Intune and Defender". */
export function joinNames(names: string[]): string {
  if (names.length <= 1) return names.join('')
  return `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}`
}
