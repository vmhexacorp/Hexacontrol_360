import type { SignInDiagnosis } from '../../api/types'

const BADGE: Record<SignInDiagnosis['certainty'], { icon: string; word: string; cls: string }> = {
  CONFIRMED: { icon: '✔', word: 'Confirmed', cls: 'ok' },
  LIKELY: { icon: '◐', word: 'Likely', cls: 'draft' },
  UNKNOWN: { icon: '?', word: 'Unknown', cls: 'neutral' },
}

/** Only static https links on microsoft.com are ever made clickable. Everything else is shown as plain text. */
export function isMicrosoftLink(url?: string | null): url is string {
  if (!url) return false
  try {
    const u = new URL(url)
    return u.protocol === 'https:' && !u.username && !u.password && (u.hostname === 'microsoft.com' || u.hostname.endsWith('.microsoft.com'))
  } catch { return false }
}

/** The plain answer: one sentence, how sure we are, and at most three things to check. Text is untrusted and rendered as text. */
export function DiagnosisPanel({ d }: { d: SignInDiagnosis }) {
  const b = BADGE[d.certainty]
  return (
    <div className="si-diagnosis" role="region" aria-label="What happened" aria-live="polite">
      <p><span className={`pill ${b.cls}`}><span aria-hidden="true">{b.icon}</span> {b.word}</span> {d.multiEvent && <span className="pill neutral">Several sign-ins</span>}</p>
      <p className="si-diag"><b>{d.headline}</b></p>
      {d.findings.length > 1 && (
        <ul className="si-findings">{d.findings.map(f => <li key={f.rank}>{f.summary}</li>)}</ul>
      )}
      {d.recommendedChecks.length > 0 && (
        <>
          <h3>What to check next</h3>
          <ol className="si-checks">
            {d.recommendedChecks.map(c => (
              <li key={c.text}>
                {isMicrosoftLink(c.portalUrl)
                  ? <a href={c.portalUrl} target="_blank" rel="noopener noreferrer">{c.text}<span className="sr-only"> (opens a Microsoft page in a new tab)</span></a>
                  : c.text}
                <div className="muted">You will know it worked when: {c.validate}</div>
              </li>
            ))}
          </ol>
        </>
      )}
      <p className="muted si-note">Wording is a draft until a Microsoft specialist has reviewed it. This tool read records only; it changed nothing.</p>
    </div>
  )
}
