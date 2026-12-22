import type { PickedEntity, ScenarioCatalogue } from '../../api/types'

// Hides developer configuration hints such as "(sample: set Graph:ScopeGroups:finance)".
export const plainLabel = (l: string) => l.replace(/\s*\((sample|not configured)[^)]*\)/i, '').replace(/\s*·\s*not configured.*$/i, '')

/** What the next answer is about. Today: the people covered and the rollout style. Picked users and time ranges join here later. */
export function ContextChips({ cat, scope, mode, onScope, onMode, picked, onRemove }: {
  cat: ScenarioCatalogue; scope: string; mode: string; onScope: (v: string) => void; onMode: (v: string) => void
  picked: PickedEntity[]; onRemove: (id: string) => void
}) {
  return (
    <div className="ad-chips" role="group" aria-label="Context for the next question">
      {picked.length > 0 && (
        <ul className="ad-picked" aria-label="Picked for the next question">
          {picked.map(p => (
            <li key={p.id}>
              <span>{p.label}</span>
              <button type="button" aria-label={`Remove ${p.label}`} onClick={() => onRemove(p.id)}>×</button>
            </li>
          ))}
        </ul>
      )}
      <label>
        <span>Which people does this cover?</span>
        <select className="select" value={scope} onChange={e => onScope(e.target.value)}>
          {cat.scopes.map(s => <option key={s.id} value={s.id}>{plainLabel(s.label)}</option>)}
        </select>
      </label>
      <label>
        <span>Rollout style</span>
        <select className="select" value={mode} onChange={e => onMode(e.target.value)}>
          {cat.modes.map(m => <option key={m.id} value={m.id}>{m.label}</option>)}
        </select>
      </label>
      <span className="ad-hint">Audit = watch only · Warn = tell users · Block = stop it.</span>
    </div>
  )
}
