import { useSignInEvent } from '../../api/hooks'
import { QueryBoundary } from '../QueryBoundary'
import { OutcomeBadge, PolicyTable, timeIn, utcTime } from './bits'

/** The evidence for one sign-in, exactly as Microsoft recorded it. No diagnosis here (that arrives with the playbooks). */
export function EventPanel({ caseId, eventId, zone }: { caseId: string; eventId: string; zone: string }) {
  const q = useSignInEvent(caseId, eventId)
  return (
    <QueryBoundary query={q} label="Loading the sign-in evidence…" compact>
      {v => {
        const e = v.event
        const rows: [string, React.ReactNode][] = [
          ['When', `${timeIn(e.timeUtc, zone)} ${zone} (${utcTime(e.timeUtc)} UTC)`],
          ['App', e.app || 'Not reported'],
          ['Client', e.client || 'Not reported'],
          ['Result', <OutcomeBadge key="o" outcome={e.outcome} />],
          ['Error code', String(e.errorCode)],
          ["Microsoft's reason", e.failureReason || 'None given'],
          ['More detail', e.additionalDetails || 'None given'],
          ['Sign-in needed', e.requirement || 'Not reported'],
          ['Device', e.deviceName ? `${e.deviceName}${e.deviceId ? ` (${e.deviceId})` : ''}` : 'Not reported'],
          ['IP address', e.ip || 'Not reported'],
          ['Place', e.location || 'Not reported'],
          ['Correlation ID', e.correlationId || 'Not reported'],
          ['Request ID', e.requestId],
        ]
        return (
          <div className="si-event">
            <h3>Selected sign-in</h3>
            <dl className="si-dl">
              {rows.map(([k, val]) => (<div key={k}><dt>{k}</dt><dd>{val}</dd></div>))}
            </dl>
            <p className="muted si-note">IP address and place are shown to the Consultant and Product Admin roles only.</p>

            <h4>Conditional Access that applied</h4>
            {!v.caDetailsAvailable
              ? <p className="si-warn">Microsoft did not return which Conditional Access policies applied to this sign-in, so none is named.</p>
              : v.applied && v.applied.length > 0
                ? <PolicyTable rows={v.applied} caption="Conditional Access policies that applied to this sign-in" />
                : <p>No Conditional Access policy applied to this sign-in.</p>}

            {v.reportOnly && v.reportOnly.length > 0 && (
              <>
                <h4>Report-only policies <span className="muted">(these did not affect this sign-in)</span></h4>
                <PolicyTable rows={v.reportOnly} caption="Report-only Conditional Access policies, listed apart because they did not block or allow this sign-in" />
              </>
            )}
            {/* When the policy list is missing the warning above already says so; the server note is shown only for the "as recorded" caveat. */}
            {v.caDetailsAvailable && v.notes.map(n => <p key={n} className="muted si-note">{n}</p>)}
          </div>
        )
      }}
    </QueryBoundary>
  )
}
