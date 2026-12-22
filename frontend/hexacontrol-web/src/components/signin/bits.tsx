import type { CaPolicyResult, SignInCase, SignInOutcome, SignInState } from '../../api/types'

// Words plus icons, never colour alone. Every text from Microsoft or the tenant is rendered as plain text by React.

const OUTCOME: Record<SignInOutcome, { icon: string; label: string }> = {
  failure: { icon: '✕', label: 'Failed' },
  interrupted: { icon: '◐', label: 'Interrupted' },
  success: { icon: '✓', label: 'Succeeded' },
}

export function OutcomeBadge({ outcome }: { outcome: SignInOutcome }) {
  const o = OUTCOME[outcome]
  return <span className={`si-badge si-${outcome}`}><span aria-hidden="true">{o.icon}</span> {o.label}</span>
}

export function EvidenceBadge({ c }: { c: Pick<SignInCase, 'evidenceStatus' | 'state'> }) {
  // No green "healthy" for empty data: "no events" is neutral, not a success.
  if (c.state === 'no-events') return <span className="si-badge si-neutral"><span aria-hidden="true">○</span> No events found</span>
  if (c.evidenceStatus === 'COMPLETE') return <span className="si-badge si-complete"><span aria-hidden="true">✓</span> Complete evidence</span>
  if (c.evidenceStatus === 'PARTIAL') return <span className="si-badge si-partial"><span aria-hidden="true">◐</span> Partial evidence</span>
  return <span className="si-badge si-unavailable"><span aria-hidden="true">!</span> Evidence unavailable</span>
}

export function timeIn(iso: string, zone: string): string {
  try {
    return new Intl.DateTimeFormat('en-GB', { timeZone: zone, hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false }).format(new Date(iso))
  } catch {
    return utcTime(iso)
  }
}
export const utcTime = (iso: string) => new Date(iso).toISOString().slice(11, 19)

export interface Notice { tone: 'info' | 'warn' | 'bad'; title: string; text: string; retry?: boolean }

/** One plain-language message per state. The states are never merged: each says what is true and what to do. */
export function noticeFor(c: Pick<SignInCase, 'state' | 'missingPermissions' | 'events'>): Notice | null {
  switch (c.state as SignInState) {
    case 'ok': return null
    case 'no-events':
      return { tone: 'info', title: 'No sign-in events were found for these filters', text: 'This does not mean the person had no problem. The checks below show what was searched and what this search cannot see.' }
    case 'no-permission':
      return { tone: 'bad', title: 'Microsoft refused access to the sign-in records', text: `${c.missingPermissions.length ? `The permission ${c.missingPermissions.join(' and ')} is missing or not approved. ` : ''}An administrator needs to grant it. This is not the same as "no events".` }
    case 'no-licence':
      return { tone: 'bad', title: 'This tenant cannot give sign-in records through this route', text: 'Reading sign-in logs needs Microsoft Entra ID P1 or P2. This is not the same as "no events".' }
    case 'outside-retention':
      return { tone: 'warn', title: 'That time is older than Microsoft keeps sign-in records', text: 'Nothing was requested. Choose a more recent time.' }
    case 'throttled':
      return { tone: 'warn', title: c.events.length ? 'Microsoft slowed the reading. This is partial' : 'Microsoft slowed the reading, so nothing could be read yet', text: 'Microsoft limits how fast sign-in logs can be read. Wait a minute, then refresh the evidence.', retry: true }
    case 'connector-off':
      return { tone: 'bad', title: 'The connection to Microsoft is not set up', text: 'No sign-in records can be read until an administrator connects the tenant.' }
    default:
      return { tone: 'bad', title: 'The sign-in records could not be read right now', text: 'Please try again.', retry: true }
  }
}

export function PolicyTable({ rows, caption }: { rows: CaPolicyResult[]; caption: string }) {
  return (
    <table className="si-table">
      <caption className="sr-only">{caption}</caption>
      <thead><tr><th scope="col">Policy</th><th scope="col">Result</th><th scope="col">Needed to sign in</th><th scope="col">Session limits</th></tr></thead>
      <tbody>
        {rows.map((p, i) => (
          <tr key={`${i}-${p.name}`}>
            <th scope="row">{p.name}</th>
            <td>{p.result}</td>
            <td>{p.grantControls.length ? p.grantControls.join(', ') : '—'}</td>
            <td>{p.sessionControls.length ? p.sessionControls.join(', ') : '—'}</td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}
