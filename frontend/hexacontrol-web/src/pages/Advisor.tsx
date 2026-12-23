import { useEffect, useRef, useState } from 'react'
import { useLocation } from 'react-router-dom'
import { ApiError } from '../api/errors'
import { useAdvisorChat, useAdvisorSuggestions, useScenarios, useTenant } from '../api/hooks'
import type { AdvisorRequest, ChatResponse, DirectoryEntity, PickedEntity } from '../api/types'
import { useCan, useRoles } from '../auth/roles'
import { liveScopes } from '../content/exampleData'
import { AdvisorShell } from '../components/advisor/AdvisorShell'
import { AnswerCard } from '../components/advisor/AnswerCard'
import { Composer, MAX_CHARS } from '../components/advisor/Composer'
import { ContextChips } from '../components/advisor/ContextChips'
import { EvidencePanel } from '../components/advisor/EvidencePanel'
import { TaskRail } from '../components/advisor/TaskRail'

interface NavState { request?: Partial<AdvisorRequest>; autorun?: boolean }

type Msg =
  | { id: number; role: 'user'; text: string }
  | { id: number; role: 'assistant'; response: ChatResponse; request: AdvisorRequest }
  | { id: number; role: 'error'; title: string; detail?: string; retry?: string }
type NewMsg = Msg extends infer M ? (M extends { id: number } ? Omit<M, 'id'> : never) : never

// Mirrors the server limits (AdvisorLlmOptions.MaxHistoryTurns; MAX_CHARS lives in Composer). The server enforces them again.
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
  const tenant = useTenant()
  const roles = useRoles()
  const chat = useAdvisorChat()
  // In a live tenant only groups whose size was really counted are offered; example groups are hidden.
  const cat = scenarios.data ? { ...scenarios.data, scopes: liveScopes(scenarios.data.scopes, tenant.data?.syntheticData === false) } : undefined

  const [messages, setMessages] = useState<Msg[]>([])
  const [draft, setDraft] = useState('')
  const [scope, setScope] = useState<string | null>(nav.request?.scope ?? null)
  const [mode, setMode] = useState<string | null>(nav.request?.mode ?? null)
  const [warning, setWarning] = useState<string | null>(null)
  const [picked, setPicked] = useState<PickedEntity[]>([])
  const nextId = useRef(1)
  const ran = useRef(false)
  const endRef = useRef<HTMLDivElement>(null)
  const inputRef = useRef<HTMLTextAreaElement>(null)

  const effScope = scope && cat?.scopes.some(x => x.id === scope) ? scope : cat?.scopes[0]?.id
  const can = useCan()
  const selLabel = cat?.scopes.find(s => s.id === effScope)?.label ?? ''
  const exampleGroup = /Graph:ScopeGroups:([\w-]+)/.exec(selLabel)?.[1]
  const effMode = mode ?? cat?.modes[0]?.id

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
    // Only people and groups still named in the text (or kept as chips for a follow-up) are sent, up to the server's limit of 5.
    const lastAnswer = [...messages].reverse().find((m): m is Extract<Msg, { role: 'assistant' }> => m.role === 'assistant')?.response.answer
    const history = messages.map(toTurn).filter((t): t is NonNullable<typeof t> => t !== null).slice(-MAX_HISTORY)
    push({ role: 'user', text })
    setDraft('')
    chat.mutate(
      {
        message: text, scope: effScope, mode: effMode, history,
        picked: picked.slice(0, 5),
        timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
        context: lastAnswer?.context,
        previousType: lastAnswer?.requestType,
      },
      {
        onSuccess: response => push({ role: 'assistant', response, request: { prompt: text, scope: effScope, mode: effMode } }),
        onError: e => {
          const p = e instanceof ApiError ? e.problem : null
          push({ role: 'error', title: p?.title ?? 'Could not answer that request.', detail: p?.detail, retry: e instanceof ApiError && e.status === 403 ? undefined : text })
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

  // Follow the conversation, but never on first open: the page must start at the top with everything visible.
  useEffect(() => { if (messages.length > 0 || chat.isPending) endRef.current?.scrollIntoView?.({ block: 'nearest' }) }, [messages.length, chat.isPending])

  const reset = () => { setMessages([]); setDraft(''); setWarning(null); setPicked([]); inputRef.current?.focus() }
  const addEntity = (e: DirectoryEntity) =>
    setPicked(ps => ps.some(p => p.id === e.id) ? ps : [...ps, { type: e.type, id: e.id, label: e.label }])
  const pick = (text: string) => { setDraft(text); inputRef.current?.focus() }

  const last = messages[messages.length - 1]
  const awaitingAnswer = last?.role === 'assistant' && !!(last.response.answer?.status === 'needs_clarification' || last.response.clarifyingQuestion)
  const latestAnswer = [...messages].reverse().find((m): m is Extract<Msg, { role: 'assistant' }> => m.role === 'assistant')
  const recent = [...new Set(messages.filter((m): m is Extract<Msg, { role: 'user' }> => m.role === 'user').map(m => m.text).reverse())].slice(0, 5)
  const sample = tenant.data?.syntheticData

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
          <h1>Ask about your tenant, or tell me what you need to achieve.</h1>
          <p className="ad-safe">
            <span aria-hidden="true">🔒</span> Read-only: nothing is deployed or changed in your tenant. Every answer shows where it came from.
          </p>
        </div>
        <div className="ad-status">
          <span className={`pill ${sample ? 'draft' : 'ok'}`}>{sample ? 'Sample data' : 'Live tenant · read-only'}</span>
          {roles[0] && <span className="pill neutral">Role: {roles[0]}</span>}
          <button type="button" className="btn" onClick={reset} disabled={messages.length === 0 && !draft}>New conversation</button>
        </div>
      </section>
      {sample && (
        <p className="ad-sample" role="note">
          <b>Sample data.</b> The numbers in these answers are examples, not your real tenant. They change when the live connection is switched on.
        </p>
      )}
      {exampleGroup && can.decide && (
        <p className="ad-example" role="note">
          <b>Using example data for this group.</b> The people and device numbers are samples because this group isn't linked to a real
          group in your Microsoft 365 yet. Ask your IT admin to set <code>Graph:ScopeGroups:{exampleGroup}</code> in the app settings.
        </p>
      )}

      <AdvisorShell
        rail={<TaskRail onPick={pick} recent={recent} disabled={chat.isPending} />}
        evidence={<EvidencePanel evidence={latestAnswer?.response.answer?.evidence ?? null} />}
      >
        <div className="panel ad-chat" aria-label="Conversation">
          <div className={`ad-thread${messages.length === 0 ? ' empty' : ''}`} aria-live="polite">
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
                <p className="muted">Pick a task on the left, or describe the business outcome in your own words. I’ll check it against your tenant summary, ask if I need more detail, then build a staged plan you can review. Or start from a common goal:</p>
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
                return (
                  <div key={m.id} className="errbox" role="alert">
                    <b>{m.title}</b>{m.detail && <div>{m.detail}</div>}
                    {m.retry && <div><button type="button" className="btn" disabled={chat.isPending} onClick={() => send(m.retry!)}>Try again</button></div>}
                  </div>
                )
              }
              return (
                <div key={m.id} className="ad-msg bot">
                  <span className="ad-avatar" aria-hidden="true">H</span>
                  <AnswerCard response={m.response} request={m.request} onAsk={send} busy={chat.isPending} />
                </div>
              )
            })}

            {chat.isPending && (
              <div className="ad-msg bot" role="status" aria-label="Analysing">
                <span className="ad-avatar" aria-hidden="true">H</span>
                <div className="ad-bubble"><span className="ad-typing"><i /><i /><i /></span> Working on it: understanding your request, then checking the control catalogue…</div>
              </div>
            )}
            <div ref={endRef} />
          </div>

          {!chat.isPending && last?.role === 'assistant' && (last.response.source === 'llm' || last.response.source === 'agent') && last.response.result && (
            <div className="ad-follow" role="group" aria-label="Suggested follow-ups">
              {FOLLOW_UPS.map(f => <button key={f} type="button" onClick={() => send(f)}>{f}</button>)}
            </div>
          )}

          <div className="ad-compose-wrap">
            <ContextChips cat={cat} scope={effScope!} mode={effMode!} onScope={setScope} onMode={setMode} picked={picked} onRemove={id => setPicked(ps => ps.filter(p => p.id !== id))} />
            <Composer value={draft} onChange={setDraft} onSend={send} onEntity={addEntity} pending={chat.isPending} warning={warning} awaitingAnswer={awaitingAnswer} inputRef={inputRef} />
          </div>
        </div>
      </AdvisorShell>
    </>
  )
}
