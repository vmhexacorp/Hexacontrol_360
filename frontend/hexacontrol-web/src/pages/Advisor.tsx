import { useEffect, useRef, useState, type FormEvent, type KeyboardEvent } from 'react'
import { useLocation } from 'react-router-dom'
import { ApiError } from '../api/errors'
import { useAdvisorChat, useAdvisorSuggestions, useScenarios } from '../api/hooks'
import type { AdvisorRequest, ChatResponse } from '../api/types'
import { AdvisorOutput } from '../components/AdvisorOutput'
import { useCan } from '../auth/roles'
import { GuidanceSources } from '../components/GuidanceSources'

// Hides developer configuration hints such as "(sample: set Graph:ScopeGroups:finance)".
const plainLabel = (l: string) => l.replace(/\s*\((sample|not configured)[^)]*\)/i, '').replace(/\s*·\s*not configured.*$/i, '')

interface NavState { request?: Partial<AdvisorRequest>; autorun?: boolean }

type Msg =
  | { id: number; role: 'user'; text: string }
  | { id: number; role: 'assistant'; response: ChatResponse; request: AdvisorRequest }
  | { id: number; role: 'error'; title: string; detail?: string }
type NewMsg = Msg extends infer M ? (M extends { id: number } ? Omit<M, 'id'> : never) : never

// Mirrors the server limits (AdvisorLlmOptions.MaxInputChars / MaxHistoryTurns). The server enforces them again.
const MAX_CHARS = 2000
const MAX_HISTORY = 8
const FOLLOW_UPS = ['Explain the main risks', 'What should I check before enforcing?', 'Start with a smaller pilot']

/** Client-side guardrail, not a complete DLP: stops the most obvious secrets being sent to the AI service. */
const SECRET_PATTERNS = [
  /\b(pass(word|wd)?|secret|api[_-]?key|client[_-]?secret|token)\s*[:=]\s*\S{6,}/i,
  /\beyJ[\w-]{8,}\.[\w-]{8,}\.[\w-]{8,}/,           // JWT-like
  /\b(AccountKey|SharedAccessSignature|Endpoint=sb:)/i, // Azure connection strings
  /-----BEGIN [A-Z ]*PRIVATE KEY-----/,
]
const CONTROL_CHARS = /[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/g

const toTurn = (m: Msg) =>
  m.role === 'user' ? { role: 'user' as const, content: m.text }
  : m.role === 'assistant' ? { role: 'assistant' as const, content: m.response.clarifyingQuestion ?? m.response.message }
  : null

export function Advisor() {
  const nav = (useLocation().state ?? {}) as NavState
  const scenarios = useScenarios()
  const suggestions = useAdvisorSuggestions()
  const chat = useAdvisorChat()
  const cat = scenarios.data

  const [messages, setMessages] = useState<Msg[]>([])
  const [draft, setDraft] = useState('')
  const [scope, setScope] = useState<string | null>(nav.request?.scope ?? null)
  const [mode, setMode] = useState<string | null>(nav.request?.mode ?? null)
  const [warning, setWarning] = useState<string | null>(null)
  const nextId = useRef(1)
  const ran = useRef(false)
  const endRef = useRef<HTMLDivElement>(null)
  const inputRef = useRef<HTMLTextAreaElement>(null)

  const effScope = scope ?? cat?.scopes[0]?.id
  const can = useCan()
  const selLabel = cat?.scopes.find(s => s.id === effScope)?.label ?? ''
  const exampleGroup = /Graph:ScopeGroups:([\w-]+)/.exec(selLabel)?.[1]
  const effMode = mode ?? cat?.modes[0]?.id
  const scopeLabel = cat?.scopes.find(s => s.id === effScope)?.label
  const modeLabel = cat?.modes.find(m => m.id === effMode)?.label

  const push = (m: NewMsg) => setMessages(ms => [...ms, { ...m, id: nextId.current++ } as Msg])

  const send = (raw: string) => {
    if (!effScope || !effMode || chat.isPending) return
    const text = raw.replace(CONTROL_CHARS, '').trim()
    if (!text) return
    if (text.length > MAX_CHARS) { setWarning(`Please keep messages under ${MAX_CHARS} characters.`); return }
    if (SECRET_PATTERNS.some(p => p.test(text))) {
      setWarning('That looks like it contains a password, key or token. Remove it and describe the requirement in words. Nothing was sent.')
      return
    }
    setWarning(null)
    const history = messages.map(toTurn).filter((t): t is NonNullable<typeof t> => t !== null).slice(-MAX_HISTORY)
    push({ role: 'user', text })
    setDraft('')
    chat.mutate(
      { message: text, scope: effScope, mode: effMode, history },
      {
        onSuccess: response => push({ role: 'assistant', response, request: { prompt: text, scope: effScope, mode: effMode } }),
        onError: e => {
          const p = e instanceof ApiError ? e.problem : null
          push({ role: 'error', title: p?.title ?? 'Could not answer that request.', detail: p?.detail })
        },
      },
    )
  }

  useEffect(() => {
    if (nav.autorun && nav.request?.prompt && !ran.current && effScope && effMode) {
      ran.current = true
      send(nav.request.prompt)
    }
    // run once, when the catalogue (scope/mode defaults) is available
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [effScope, effMode])

  useEffect(() => { endRef.current?.scrollIntoView?.({ block: 'nearest' }) }, [messages.length, chat.isPending])

  const onSubmit = (e: FormEvent) => { e.preventDefault(); send(draft) }
  const onKey = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); send(draft) }
  }
  const reset = () => { setMessages([]); setDraft(''); setWarning(null); inputRef.current?.focus() }

  // The plan canvas shows the latest validated recommendation.
  const latestPlan = [...messages].reverse().find((m): m is Extract<Msg, { role: 'assistant' }> => m.role === 'assistant' && !!m.response.result)
  const last = messages[messages.length - 1]
  const awaitingAnswer = last?.role === 'assistant' && !!last.response.clarifyingQuestion

  if (!cat) {
    return (
      <section className="panel" style={{ marginTop: 0 }}>
        <h1>Policy Advisor</h1>
        {scenarios.isError
          ? <div className="errbox" role="alert">Could not load the advisor. <button className="btn" type="button" onClick={() => void scenarios.refetch()}>Retry</button></div>
          : <div className="skeleton" role="status" aria-label="Loading" />}
      </section>
    )
  }

  return (
    <>
      <section className="ad-head">
        <div>
          <p className="eyebrow">POLICY ADVISOR</p>
          <h1>Tell me what you need to achieve. I’ll plan how to get there safely.</h1>
          <p className="ad-safe">
            <span aria-hidden="true">🔒</span> Recommendation only: nothing is deployed or changed in your tenant. Answers are checked against the validated control catalogue.
          </p>
        </div>
        <div className="ad-ctx" role="group" aria-label="Plan context">
          <label>Which people does this cover?
            <select className="select" value={effScope} onChange={e => setScope(e.target.value)}>
              {cat.scopes.map(s => <option key={s.id} value={s.id}>{plainLabel(s.label)}</option>)}
            </select>
            <span className="ad-hint">Changes the user and device numbers in the plan.</span>
          </label>
          <label>Rollout style
            <select className="select" value={effMode} onChange={e => setMode(e.target.value)}>
              {cat.modes.map(m => <option key={m.id} value={m.id}>{m.label}</option>)}
            </select>
            <span className="ad-hint">Audit = watch only · Warn = tell users · Block = stop it.</span>
          </label>
          <button type="button" className="btn" onClick={reset} disabled={messages.length === 0 && !draft}>New conversation</button>
        </div>
        {exampleGroup && can.decide && (
          <p className="ad-example" role="note">
            <b>Using example data for this group.</b> The people and device numbers are samples because this group isn't linked to a real
            group in your Microsoft 365 yet. Ask your IT admin to set <code>Graph:ScopeGroups:{exampleGroup}</code> in the app settings.
          </p>
        )}
      </section>

      <section className="ad-grid">
        <div className="panel ad-chat" aria-label="Conversation">
          <div className="ad-thread" aria-live="polite">
            {messages.length === 0 && (
              <div className="ad-empty">
                {!!suggestions.data?.length && (
                  <div className="ad-attn" aria-label="Needs attention in your tenant">
                    <h2>Needs your attention</h2>
                    <p className="muted">Based on what I can see in your tenant right now. Pick one and I’ll build a plan.</p>
                    <div className="ad-suggest">
                      {suggestions.data.map(x => (
                        <button key={x.scenarioId} type="button" className={`ad-sug ${x.severity === 'Critical' ? 'bad' : 'warn'}`} disabled={chat.isPending} onClick={() => send(x.prompt)}>
                          <span className={`sev ${x.severity === 'Critical' ? 'bad' : 'warn'}`}>{x.severity}</span>
                          <b>{x.title}</b>
                          <span className="ad-sug-why">{x.why}</span>
                          <span className="ad-sug-go">Plan this →</span>
                        </button>
                      ))}
                    </div>
                  </div>
                )}
                <h2>How can I help secure your Microsoft 365?</h2>
                <p className="muted">Describe the business outcome in your own words. I’ll look at your tenant, ask if I need more detail, then build a staged plan you can review. Or start from a common goal:</p>
                <div className="ad-starters">
                  {cat.scenarios.map(s => (
                    <button key={s.scenarioId} type="button" className="ad-starter" disabled={chat.isPending} onClick={() => send(s.prompt)}>
                      <b>{s.chip}</b><span>{s.objective}</span>
                    </button>
                  ))}
                </div>
              </div>
            )}

            {messages.map(m => {
              if (m.role === 'user') return <div key={m.id} className="ad-msg user"><div className="ad-bubble">{m.text}</div></div>
              if (m.role === 'error') {
                return <div key={m.id} className="errbox" role="alert"><b>{m.title}</b>{m.detail && <div>{m.detail}</div>}</div>
              }
              const r = m.response
              const text = r.narrative?.summary ?? r.message
              return (
                <div key={m.id} className="ad-msg bot">
                  <span className="ad-avatar" aria-hidden="true">H</span>
                  <div className="ad-bubble">
                    <div className="ad-tags">
                      {r.source === 'agent' && <span className="pill neutral">AI advisor · read your tenant data (view-only) · checked against catalogue {r.catalogueVersion}</span>}
                      {r.source === 'llm' && <span className="pill neutral">AI-assisted · checked against catalogue {r.catalogueVersion}</span>}
                      {r.source === 'fallback' && <span className="pill draft">Standard advisor (AI unavailable)</span>}
                      {r.result?.status && <span className="pill draft">Draft pending SME validation</span>}
                      {r.tier === 'ai-suggested' && <span className="pill draft">AI-suggested · needs expert review</span>}
                    </div>
                    {r.tier === 'ai-suggested' && (
                      <div className="ad-caution" role="note">
                        <b>Not a validated plan.</b> This comes from general Microsoft guidance, not from your approved control catalogue.
                        Have a Microsoft specialist review it before anyone acts on it. No policy draft is offered for this answer.
                      </div>
                    )}
                    {text && <p className="ad-text">{text}</p>}
                    {r.clarifyingQuestion && <p className="ad-question"><b>{r.clarifyingQuestion}</b></p>}
                    {r.notice && <p className="muted ad-text">{r.notice}</p>}
                    {r.supportedScenarios && (
                      <div className="ad-starters compact">
                        {r.supportedScenarios.map(s => (
                          <button key={s.scenarioId} type="button" className="ad-starter" disabled={chat.isPending} onClick={() => send(s.prompt)}>
                            <b>{s.chip}</b>
                          </button>
                        ))}
                      </div>
                    )}
                    <GuidanceSources sources={r.sources} />
                    {!!r.steps?.length && (
                      <details className="ad-steps">
                        <summary>What I checked ({r.steps.length})</summary>
                        <ul>{r.steps.map(st => <li key={st}>{st}</li>)}</ul>
                        <p className="muted">View-only: I read aggregate facts and never change anything.</p>
                      </details>
                    )}
                    {r.result && <p className="ad-planref">✓ Plan updated on the right: {r.result.scenarioId} · {r.result.scope.label} · {r.result.enforcementMode.label}</p>}
                  </div>
                </div>
              )
            })}

            {chat.isPending && (
              <div className="ad-msg bot" role="status" aria-label="Analysing">
                <span className="ad-avatar" aria-hidden="true">H</span>
                <div className="ad-bubble"><span className="ad-typing"><i /><i /><i /></span> Checking your requirement against the control catalogue…</div>
              </div>
            )}
            <div ref={endRef} />
          </div>

          {!chat.isPending && last?.role === 'assistant' && (last.response.source === 'llm' || last.response.source === 'agent') && last.response.result && (
            <div className="ad-follow" role="group" aria-label="Suggested follow-ups">
              {FOLLOW_UPS.map(f => <button key={f} type="button" onClick={() => send(f)}>{f}</button>)}
            </div>
          )}

          <form className="ad-composer" onSubmit={onSubmit}>
            {warning && <div className="ad-warn" role="alert">{warning}</div>}
            <div className="ad-input">
              <textarea
                ref={inputRef}
                aria-label="Describe what you want to protect or improve"
                value={draft}
                rows={2}
                maxLength={MAX_CHARS}
                placeholder={awaitingAnswer ? 'Type your answer…' : 'e.g. Stop Finance documents going to public AI websites'}
                onChange={e => setDraft(e.target.value)}
                onKeyDown={onKey}
              />
              <button className="btn primary" type="submit" disabled={chat.isPending || !draft.trim()}>Send</button>
            </div>
            <div className="ad-foot">
              <span>Enter to send · Shift+Enter for a new line{draft.length > MAX_CHARS * 0.75 && ` · ${draft.length}/${MAX_CHARS}`}</span>
              <span>AI can make mistakes. Every recommendation needs administrator review. Don’t paste passwords or personal data.</span>
            </div>
          </form>
        </div>

        <aside className="panel ad-plan" aria-labelledby="plan-title">
          <h2 id="plan-title">Your plan</h2>
          {last?.role === 'assistant' && last.response.tier === 'ai-suggested' && (
            <div className="ad-caution" role="note">
              <b>Advisory answer, no validated plan.</b> The latest reply is AI-suggested guidance for something outside the approved catalogue.
              {latestPlan ? ' The plan below is from an earlier question.' : ''}
            </div>
          )}
          {latestPlan?.response.result ? (
            <>
              <p className="muted ad-plansub">{latestPlan.response.result.objective}</p>
              <AdvisorOutput key={latestPlan.id} result={latestPlan.response.result} request={latestPlan.request} narrative={latestPlan.response.narrative} />
            </>
          ) : (
            <div className="ad-plan-empty">
              <p>Your plan will build here as we talk:</p>
              <ol>
                <li>Recommended controls and why</li>
                <li>Staged rollout (audit → warn → block)</li>
                <li>Prerequisites, risks and conflicts</li>
                <li>A draft policy and impact preview you can send for approval</li>
              </ol>
              <p className="muted">Currently set to: {scopeLabel} · {modeLabel}</p>
            </div>
          )}
        </aside>
      </section>
    </>
  )
}
