import { useState, type FormEvent } from 'react'
import type { AdvisorRequest } from '../api/types'
import { useScenarios } from '../api/hooks'

interface Props {
  heading: string
  /** The Executive page's advisor prompt is its h1; elsewhere it is an h2. */
  headingLevel?: 'h1' | 'h2'
  intro?: string
  /** Executive page shows chips + prompt only; scope/mode use their defaults. */
  compact?: boolean
  busy?: boolean
  onSubmit: (r: AdvisorRequest) => void
  initial?: Partial<AdvisorRequest>
  /** Chat mode: empty the text box after sending so the next line is a follow-up. */
  clearOnSubmit?: boolean
  placeholder?: string
}

export function AdvisorForm({ heading, headingLevel = 'h2', intro, compact, busy, onSubmit, initial, clearOnSubmit, placeholder }: Props) {
  const scenarios = useScenarios()
  const cat = scenarios.data
  // null = untouched, so defaults come from the server catalogue without effects.
  const [prompt, setPrompt] = useState<string | null>(initial?.prompt ?? null)
  const [scenarioId, setScenarioId] = useState<string | undefined>(initial?.scenarioId)
  const [scope, setScope] = useState<string | null>(initial?.scope ?? null)
  const [mode, setMode] = useState<string | null>(initial?.mode ?? null)

  const Heading = headingLevel
  const head = (
    <>
      <Heading>{heading}</Heading>
      {intro && <p>{intro}</p>}
    </>
  )

  if (!cat) {
    return (
      <section className="panel advisor">
        {head}
        {scenarios.isError ? (
          <div className="errbox" role="alert">
            Could not load scenarios. <button className="btn" type="button" onClick={() => void scenarios.refetch()}>Retry</button>
          </div>
        ) : (
          <div className="skeleton" role="status" aria-label="Loading" />
        )}
      </section>
    )
  }

  const effPrompt = prompt ?? cat.scenarios[0]?.prompt ?? ''
  const effScenario = prompt === null ? (scenarioId ?? cat.scenarios[0]?.scenarioId) : scenarioId
  const effScope = scope ?? cat.scopes[0].id
  const effMode = mode ?? cat.modes[0].id

  const submit = (e: FormEvent) => {
    e.preventDefault()
    onSubmit({ scenarioId: effScenario, prompt: effPrompt, scope: effScope, mode: effMode })
    if (clearOnSubmit) { setPrompt(''); setScenarioId(undefined) }
  }

  return (
    <form className="panel advisor" onSubmit={submit}>
      {head}
      <div className="chips" role="group" aria-label="Scenarios">
        {cat.scenarios.map(s => (
          <button
            key={s.scenarioId}
            type="button"
            aria-pressed={effScenario === s.scenarioId}
            onClick={() => { setPrompt(s.prompt); setScenarioId(s.scenarioId) }}
          >
            {s.chip}
          </button>
        ))}
      </div>
      <div className="ask">
        <input
          aria-label="Describe what you want to protect or improve"
          value={effPrompt}
          placeholder={placeholder}
          onChange={e => { setPrompt(e.target.value); setScenarioId(undefined) }}
        />
      </div>
      <div className="ask">
        {!compact && (
          <>
            <select className="select" aria-label="Scope" value={effScope} onChange={e => setScope(e.target.value)}>
              {cat.scopes.map(s => <option key={s.id} value={s.id}>{s.label}</option>)}
            </select>
            <select className="select" aria-label="Enforcement mode" value={effMode} onChange={e => setMode(e.target.value)}>
              {cat.modes.map(m => <option key={m.id} value={m.id}>{m.label}</option>)}
            </select>
          </>
        )}
        <button className="btn primary" type="submit" disabled={busy}>{busy ? 'Analysing…' : 'Analyse'}</button>
      </div>
    </form>
  )
}
