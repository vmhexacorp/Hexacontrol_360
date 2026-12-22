import { useState } from 'react'
import { api, ApiError } from '../../api/client'
import type { RowsResponse, TableData } from '../../api/types'

/**
 * A real table: header cells with scope, a caption that says how many rows are shown and how many exist. On a phone each row stacks
 * (the CSS reads data-label). Cells are plain text. Long tables load 50 more rows at a time from the server's short-lived copy.
 */
export function DataTable({ title, data, answerId }: { title?: string | null; data: TableData; answerId?: string | null }) {
  const [rows, setRows] = useState(data.rows)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const more = data.pageable && !!answerId && rows.length < data.total

  const load = async () => {
    setBusy(true); setError(null)
    try {
      const r = await api.get<RowsResponse>(`/advisor/answers/${answerId}/rows?offset=${rows.length}`)
      setRows(x => [...x, ...r.rows])
    } catch (e) {
      setError(e instanceof ApiError && e.status === 404 ? 'This table has expired. Ask the question again to see more rows.' : 'Could not load more rows. Please try again.')
    } finally { setBusy(false) }
  }

  return (
    <div className="ad-table-wrap">
      <table className="ad-table">
        <caption>
          <b>{title}</b>
          <span> · Showing {rows.length} of {data.total}{rows.length < data.total && !data.pageable ? ' (the rest are not shown)' : ''}</span>
        </caption>
        <thead><tr>{data.columns.map(c => <th key={c} scope="col">{c}</th>)}</tr></thead>
        <tbody>
          {rows.map((r, i) => (
            <tr key={i}>{r.map((cell, j) => <td key={j} data-label={data.columns[j]}>{cell}</td>)}</tr>
          ))}
        </tbody>
      </table>
      {more && <button type="button" className="btn" disabled={busy} onClick={() => void load()}>{busy ? 'Loading…' : `Show next ${Math.min(50, data.total - rows.length)}`}</button>}
      {error && <p className="errbox" role="alert">{error}</p>}
    </div>
  )
}
