import { useEffect, useState } from 'react'
import { useLookup } from '../../api/hooks'
import type { DirectoryEntity } from '../../api/types'

// A trailing "@something" in the box. Only this trailing form opens the picker.
const MENTION = /@([\p{L}\p{N} .'_-]{0,40})$/u

const TYPE_LABEL = { user: 'Person', group: 'Group', device: 'Device' } as const

function useDebounced(v: string, ms: number) {
  const [d, setD] = useState(v)
  useEffect(() => { const t = setTimeout(() => setD(v), ms); return () => clearTimeout(t) }, [v, ms])
  return d
}

/**
 * State for the @ picker. Names are chosen from the directory, never typed as free text, because a typed name cannot be matched to
 * the right account or kept out of the AI service reliably. Searches people and groups; the server checks the role again.
 */
export function usePicker(value: string) {
  const raw = MENTION.exec(value)?.[1] ?? null
  const query = useDebounced((raw ?? '').trim(), 250)
  const [dismissedFor, setDismissedFor] = useState<string | null>(null)
  const [active, setActive] = useState(0)
  const wanted = raw !== null && query.length >= 2 && dismissedFor !== value
  const users = useLookup('user', wanted ? query : '')
  const groups = useLookup('group', wanted ? query : '')
  const options: DirectoryEntity[] = wanted ? [...(users.data?.items ?? []), ...(groups.data?.items ?? [])].slice(0, 8) : []
  const denied = wanted && (users.isError || groups.isError) && options.length === 0
  const missing = [...(users.data?.missingPermissions ?? []), ...(groups.data?.missingPermissions ?? [])]
  const loading = wanted && (users.isFetching || groups.isFetching) && options.length === 0
  const open = raw !== null && dismissedFor !== value && (options.length > 0 || denied || missing.length > 0 || (wanted && !loading))
  useEffect(() => { setActive(0) }, [query])
  return {
    open, options, active, setActive, denied, missing, loading,
    dismiss: () => setDismissedFor(value),
    /** The text with the trailing @query replaced by the chosen name. */
    apply: (e: DirectoryEntity) => value.replace(MENTION, `@${e.label} `),
  }
}

export function PickerList({ id, picker, onPick }: { id: string; picker: ReturnType<typeof usePicker>; onPick: (e: DirectoryEntity) => void }) {
  if (!picker.open) return <div className="sr-only" role="status" aria-live="polite" />
  return (
    <div className="ad-picker">
      <div className="sr-only" role="status" aria-live="polite">
        {picker.options.length > 0 ? `${picker.options.length} results. Use the up and down arrow keys, then Enter.` : 'No results.'}
      </div>
      {picker.options.length > 0 ? (
        <ul id={id} role="listbox" aria-label="People and groups">
          {picker.options.map((o, i) => (
            <li
              key={o.id}
              id={`${id}-${i}`}
              role="option"
              aria-selected={i === picker.active}
              className={i === picker.active ? 'on' : undefined}
              onMouseDown={e => { e.preventDefault(); onPick(o) }}
              onMouseEnter={() => picker.setActive(i)}
            >
              <b>{o.label}</b>
              <span>{TYPE_LABEL[o.type]}{o.detail ? ` · ${o.detail}` : ''}</span>
            </li>
          ))}
        </ul>
      ) : picker.denied || picker.missing.length > 0 ? (
        <p className="ad-picker-note">
          {picker.missing.length > 0
            ? `People search needs the permission ${picker.missing.join(', ')}. Ask an administrator to grant it.`
            : 'People search is not available for your role, or is switched off.'}
        </p>
      ) : (
        <p className="ad-picker-note">No one matches. Check the spelling.</p>
      )}
    </div>
  )
}
