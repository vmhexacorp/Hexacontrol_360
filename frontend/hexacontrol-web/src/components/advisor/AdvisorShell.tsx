import type { ReactNode } from 'react'

/** Three columns on wide screens (task rail, conversation, evidence); the rail becomes a row at tablet width; one column on a phone. */
export function AdvisorShell({ rail, evidence, children }: { rail: ReactNode; evidence: ReactNode; children: ReactNode }) {
  return (
    <div className="ad-shell">
      {rail}
      <div className="ad-main">{children}</div>
      {evidence}
    </div>
  )
}
