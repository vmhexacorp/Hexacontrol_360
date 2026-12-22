export interface Task { id: string; label: string; example: string; soon?: boolean }

export const TASKS: Task[] = [
  { id: 'investigate', label: 'Investigate a sign-in problem', example: 'Why could @' },
  { id: 'lookup', label: 'Look up licences', example: 'Which licences are assigned to @' },
  { id: 'report', label: 'Get a report', example: 'Generate Windows Intune compliance report' },
  { id: 'draft', label: 'Draft a change', example: 'Require MFA for all administrators' },
  { id: 'howto', label: 'Ask how something works', example: 'How does Conditional Access work?' },
]

/** Left column: what you can do here, and what you asked this visit. Recent questions live in memory only, never in browser storage. */
export function TaskRail({ onPick, recent, disabled }: { onPick: (text: string) => void; recent: string[]; disabled?: boolean }) {
  return (
    <nav className="ad-rail" aria-label="What would you like to do?">
      <h2>Start here</h2>
      <ul>
        {TASKS.map(t => (
          <li key={t.id}>
            <button type="button" disabled={disabled} onClick={() => onPick(t.example)} title={t.example}>
              {t.label}{t.soon && <span className="ad-soon">Next release</span>}
            </button>
          </li>
        ))}
      </ul>
      {recent.length > 0 && (
        <>
          <h2>Recent</h2>
          <ul className="recent">
            {recent.map((q, i) => (
              <li key={`${i}-${q}`}><button type="button" disabled={disabled} onClick={() => onPick(q)}>{q}</button></li>
            ))}
          </ul>
          <p className="muted ad-rail-note">This visit only.</p>
        </>
      )}
    </nav>
  )
}
