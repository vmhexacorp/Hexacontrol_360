import { useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import type { UseQueryResult } from '@tanstack/react-query'

/** Visible loading state: spinner, message, shimmer rows, and a "still working" hint if the API is slow. */
function Loading({ label }: { label: string }) {
  const [slow, setSlow] = useState(false)
  useEffect(() => {
    const t = setTimeout(() => setSlow(true), 4000)
    return () => clearTimeout(t)
  }, [])
  return (
    <div className="loading-panel" role="status" aria-label="Loading" aria-live="polite">
      <div className="loading-head">
        <span className="spinner" aria-hidden="true" />
        <div>
          <b>{label}</b>
          <div className="meta">
            {slow ? 'Still working — the service may be waking up. Thanks for your patience.' : 'Please wait a moment…'}
          </div>
        </div>
      </div>
      <div className="skeleton-row" aria-hidden="true" />
      <div className="skeleton-row short" aria-hidden="true" />
      <div className="skeleton-row" aria-hidden="true" />
    </div>
  )
}

/** Loading panel while pending, inline error with retry; never a blank panel. */
export function QueryBoundary<T>({
  query,
  children,
  label = 'Loading data…',
  compact = false,
}: {
  query: UseQueryResult<T>
  children: (data: T) => ReactNode
  label?: string
  compact?: boolean
}) {
  if (query.isPending && compact) {
    return (
      <div className="loading-head" role="status" aria-label="Loading">
        <span className="spinner" aria-hidden="true" />
        <span>{label}</span>
      </div>
    )
  }
  if (query.isPending) return <Loading label={label} />
  if (query.isError) {
    return (
      <div className="errbox" role="alert">
        <b>Could not load this data.</b>
        <div className="meta">{query.error.message}</div>
        <button className="btn" onClick={() => void query.refetch()}>Retry</button>
      </div>
    )
  }
  return <>{children(query.data)}</>
}
