import type { SignInEventRow } from '../../api/types'
import { OutcomeBadge, timeIn, utcTime } from './bits'

/** Events in time order. Each is a button, so the list works with a keyboard and a screen reader. */
export function Timeline({ events, zone, selected, onSelect }: { events: SignInEventRow[]; zone: string; selected: string | null; onSelect: (id: string) => void }) {
  return (
    <ol className="si-timeline" aria-label="Sign-in timeline, oldest first">
      {events.map(e => (
        <li key={e.id}>
          <button type="button" aria-pressed={selected === e.id} onClick={() => onSelect(e.id)}>
            <span className="si-time">{timeIn(e.timeUtc, zone)}<span className="muted"> ({utcTime(e.timeUtc)} UTC)</span></span>
            <span className="si-app">{e.app || 'Unknown app'}</span>
            <OutcomeBadge outcome={e.outcome} />
            {e.errorCode !== 0 && <span className="muted">Error {e.errorCode}</span>}
          </button>
        </li>
      ))}
    </ol>
  )
}
