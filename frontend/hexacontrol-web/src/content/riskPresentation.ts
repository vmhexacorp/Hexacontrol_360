import type { Workload } from '../api/types'

/**
 * Plain-language wording for the Executive page. The API returns a finding id such as "entra-1" and a long
 * technical sentence; it has no short title or owning team, so those live here.
 *
 * Ids are `{workload}-{n}` and stable (see the Fd(...) calls in GraphPostureSource.*.cs). The wording and the
 * default owners are drafts: confirm them with the Product Owner.
 */

export const WORKLOAD_ORDER: Workload[] = ['entra', 'defender', 'intune', 'purview', 'azure']

export const WORKLOAD_NAME: Record<Workload, string> = {
  entra: 'Entra', defender: 'Defender', intune: 'Intune', purview: 'Purview', azure: 'Azure',
}

/** What each workload's score measures (confirmed from the collectors: MFA %, Secure Score %, compliant %, healthy assessments %). */
export const SCORE_CAPTION: Partial<Record<Workload, string>> = {
  entra: 'MFA registration',
  defender: 'Secure Score',
  intune: 'compliant devices',
  azure: 'healthy security assessments',
}

/** Plain-language reason for each score, for non-technical readers (confirmed from the collectors). */
export const SCORE_BASIS: Record<Workload, string> = {
  entra: 'Share of people registered for multi-factor sign-in (MFA), a second check on top of the password.',
  defender: "Microsoft's own Secure Score: points earned for security settings that are turned on, out of the maximum possible.",
  intune: 'Share of enrolled company devices that meet your security rules (called compliant).',
  azure: 'Share of Defender for Cloud security checks that passed, out of all the checks run.',
  purview: 'No score is given: there is no approved way yet to score data protection. Live findings are shown instead.',
}
export const NOT_ASSESSED_BASIS = 'No live data yet, so no score is shown. Open the card to see why.'

/** The finding whose own sentence carries the numbers behind each score. Shown as read from the API, never retyped. */
export const SCORE_EVIDENCE_FINDING: Partial<Record<Workload, string>> = {
  entra: 'entra-1',
  defender: 'defender-2',
  intune: 'intune-1',
  azure: 'azure-2',
}

export const DEFAULT_OWNER: Record<Workload, string> = {
  entra: 'Identity team',
  defender: 'Security Operations',
  intune: 'Endpoint team',
  purview: 'Data protection team',
  azure: 'Cloud platform team',
}

const TITLE: Record<string, string> = {
  'entra-1': 'Privileged account protection',
  'entra-2': 'Conditional Access coverage',
  'entra-3': 'Privileged role assignments',
  'entra-4': 'Inactive guest accounts',
  'defender-1': 'Open Defender incidents',
  'defender-2': 'Microsoft Secure Score gaps',
  'defender-3': 'Defender device onboarding',
  'defender-4': 'Attack surface reduction activity',
  'intune-1': 'Device noncompliance',
  'intune-2': 'Device encryption',
  'intune-3': 'Stale devices',
  'purview-1': 'Sensitivity labels',
  'purview-2': 'Retention labels',
  'purview-3': 'External sharing activity',
  'purview-4': 'Endpoint data loss prevention activity',
  'purview-5': 'Data loss prevention alerts',
  'purview-6': 'eDiscovery cases',
  'purview-7': 'Cloud app alerts',
  'purview-8': 'Cloud app discovery',
  'azure-1': 'Defender for Cloud coverage',
  'azure-2': 'Cloud security assessments',
  'azure-3': 'Public IP exposure',
  'azure-4': 'Backup and Key Vault checks',
}

export function riskTitle(workload: Workload, findingId: string): string {
  return TITLE[findingId] ?? `${WORKLOAD_NAME[workload]} finding`
}

export function riskOwner(workload: Workload): string {
  return DEFAULT_OWNER[workload] ?? 'Unassigned'
}

/** Words that mean "what should we fix first": these go to the plan, because the advisor has no scenario for them. */
const PRIORITY_QUESTION = /\b(fix|do|start|tackle|address|handle|focus)\b.*\bfirst\b|\bpriorit|what to fix|where (do|should) (we|i) start|top risks?|most (urgent|important|serious)/i

export function askDestination(text: string): '/plan' | '/advisor' {
  return PRIORITY_QUESTION.test(text) ? '/plan' : '/advisor'
}
