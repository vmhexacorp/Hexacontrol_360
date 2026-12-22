import type { GuidanceSource } from '../api/types'

/**
 * Only https links on microsoft.com hosts are ever rendered as links. The server already restricts the library to these,
 * but the page does not trust that: a bad value is shown as plain text, never as a clickable link.
 */
export function safeMicrosoftUrl(url: string): string | null {
  try {
    const u = new URL(url)
    const okHost = u.hostname === 'microsoft.com' || u.hostname.endsWith('.microsoft.com')
    return u.protocol === 'https:' && okHost && !u.username && !u.password ? u.toString() : null
  } catch {
    return null
  }
}

export function GuidanceSources({ sources }: { sources?: GuidanceSource[] | null }) {
  if (!sources?.length) return null
  return (
    <div className="ad-sources">
      <b>Sources from Microsoft Learn</b> <span className="muted">(summaries are pending specialist review)</span>
      <ul>
        {sources.map(s => {
          const href = safeMicrosoftUrl(s.url)
          return (
            <li key={s.id}>
              {href ? <a href={href} target="_blank" rel="noopener noreferrer">{s.title}</a> : <span>{s.title}</span>}
            </li>
          )
        })}
      </ul>
    </div>
  )
}
