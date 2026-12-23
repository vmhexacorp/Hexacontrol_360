import { useState } from 'react'
import { Link } from 'react-router-dom'
import { api, ApiError } from '../../api/client'
import { DataTable } from './DataTable'
import type { AdvisorAnswer, AdvisorRequest, ChatResponse, Confidence, RequestType } from '../../api/types'
import { AdvisorOutput } from '../AdvisorOutput'
import { GuidanceSources } from '../GuidanceSources'
import { ChangeStepper } from './ChangeStepper'
import { EvidenceList } from './EvidencePanel'

const TYPE_LABEL: Record<RequestType, string> = {
  GENERAL_KNOWLEDGE: 'How it works',
  TENANT_QUERY: 'Your tenant',
  INVESTIGATION: 'Investigation',
  REPORT: 'Report',
  CHANGE_DRAFT: 'Change draft',
}
const CONFIDENCE_LABEL: Record<Confidence, string> = {
  confirmed: 'Confirmed by a record',
  likely: 'Likely: not yet checked against your live records',
  unknown: 'Not confirmed',
}
const STATUS_LABEL: Partial<Record<AdvisorAnswer['status'], string>> = {
  needs_clarification: 'Needs one more detail',
  partial: 'Partial answer',
  unsupported: 'Cannot answer yet',
  error: 'Something went wrong',
}

/** For a server that does not send `answer` yet: build the same card from the older fields. */
function fallbackAnswer(r: ChatResponse): AdvisorAnswer {
  const status = r.result ? 'answered' : r.clarifyingQuestion ? 'needs_clarification' : r.intent === 'out_of_scope' ? 'unsupported' : 'answered'
  return {
    requestType: r.result ? 'CHANGE_DRAFT' : 'GENERAL_KNOWLEDGE', status,
    headline: r.clarifyingQuestion ?? r.narrative?.summary ?? r.message,
    confidence: r.result ? 'likely' : 'unknown', evidence: [],
    blocks: r.result ? [{ kind: 'PolicyDraft', policy: r.result }] : [],
    unknowns: r.notice ? [r.notice] : [],
    nextActions: (r.supportedScenarios ?? []).slice(0, 3).map(s => ({ label: s.chip, kind: 'ask' as const, value: s.prompt })),
    context: {},
  }
}

/**
 * One answer, always in the same order: type and confidence, the direct answer, the main block, what could not be checked,
 * at most three actions, then technical details. All text is rendered as plain text.
 */
export function AnswerCard({ response, request, onAsk, busy }: {
  response: ChatResponse; request: AdvisorRequest; onAsk: (text: string) => void; busy: boolean
}) {
  const a = response.answer ?? fallbackAnswer(response)
  const [submitted, setSubmitted] = useState(false)
  const policy = a.blocks.find(b => b.kind === 'PolicyDraft')?.policy ?? null
  const stepsBlock = a.blocks.find(b => b.kind === 'Steps')
  const steps = stepsBlock?.items ?? response.steps ?? null
  const timeline = a.blocks.find(b => b.kind === 'Timeline')
  const links = a.blocks.find(b => b.kind === 'Links')?.links ?? response.sources ?? null
  const metrics = a.blocks.find(b => b.kind === 'Metrics')?.metrics ?? null
  const asking = a.status === 'needs_clarification'
  const tables = a.blocks.filter(b => b.table)
  const actions = a.nextActions.filter(n => n.kind === 'ask').slice(0, 3)
  const signInAction = a.nextActions.find(n => n.kind === 'open-signin')
  const exportAction = a.nextActions.find(n => n.kind === 'export')
  const [downloading, setDownloading] = useState(false)
  const [downloadError, setDownloadError] = useState<string | null>(null)

  const download = async () => {
    if (!exportAction) return
    setDownloading(true); setDownloadError(null)
    try {
      const { blob, filename } = await api.download(`/advisor/answers/${exportAction.value}/export?format=csv`)
      const url = URL.createObjectURL(blob)
      const link = document.createElement('a')
      link.href = url; link.download = filename
      document.body.appendChild(link); link.click(); link.remove()
      URL.revokeObjectURL(url)
    } catch (e) {
      setDownloadError(e instanceof ApiError && e.status === 404 ? 'This table has expired. Ask the question again, then download.'
        : e instanceof ApiError && e.status === 403 ? 'Your role cannot download this.' : 'Could not download the file. Please try again.')
    } finally { setDownloading(false) }
  }

  return (
    <article className="ad-card" aria-label={`${TYPE_LABEL[a.requestType]} answer`}>
      <div className="ad-tags">
        <span className="pill neutral">{TYPE_LABEL[a.requestType]}</span>
        <span className={`pill ${a.confidence === 'confirmed' ? 'ok' : 'draft'}`}>{CONFIDENCE_LABEL[a.confidence]}</span>
        {STATUS_LABEL[a.status] && <span className="pill draft">{STATUS_LABEL[a.status]}</span>}
        {a.label && <span className="pill neutral">{a.label}</span>}
        {policy?.status && <span className="pill draft">Draft pending SME validation</span>}
        {response.tier === 'ai-suggested' && <span className="pill draft">AI-suggested · needs expert review</span>}
        {response.source === 'fallback' && <span className="pill draft">Standard advisor (AI unavailable)</span>}
      </div>

      {response.tier === 'ai-suggested' && (
        <div className="ad-caution" role="note">
          <b>Not a validated plan.</b> This comes from general Microsoft guidance, not from your approved control catalogue.
          Have a Microsoft specialist review it before anyone acts on it. No policy draft is offered for this answer.
        </div>
      )}

      {asking
        ? <p className="ad-question"><b>{a.headline}</b></p>
        : a.headline && <p className="ad-headline">{a.headline}</p>}

      {metrics && (
        <dl className="ad-metrics">
          {metrics.map(m => <div key={m.label}><dt>{m.label}</dt><dd>{m.value}</dd></div>)}
        </dl>
      )}

      {policy && (
        <>
          <ChangeStepper submitted={submitted} />
          <AdvisorOutput result={policy} request={request} narrative={response.narrative} onSubmitted={() => setSubmitted(true)} />
        </>
      )}

      {tables.map(b => <DataTable key={b.title} title={b.title} data={b.table!} answerId={a.exportId} />)}

      {timeline?.timeline && timeline.timeline.length > 0 && (
        <section className="ad-timeline" aria-label={timeline.title ?? 'Timeline'}>
          <h3>{timeline.title ?? 'Timeline'}</h3>
          <ol>
            {timeline.timeline.map((t, i) => (
              <li key={`${t.at}-${i}`} className={t.status}>
                <span className="ad-tl-dot" aria-hidden="true">{t.status === 'ok' ? '✓' : t.status === 'bad' ? '✕' : '!'}</span>
                <div>
                  <time dateTime={t.at}>{new Date(t.at).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' })}</time>
                  <b>{t.title}</b>
                  {t.detail && <p>{t.detail}</p>}
                </div>
              </li>
            ))}
          </ol>
        </section>
      )}

      {!policy && !!steps?.length && (
        <section className="ad-block-steps">
          {stepsBlock?.title && <h3>{stepsBlock.title}</h3>}
          <ul>{steps.map(s => <li key={s}>{s}</li>)}</ul>
        </section>
      )}
      <GuidanceSources sources={links} />

      {a.unknowns.length > 0 && (
        <div className="ad-unknowns">
          <h3>What we could not check</h3>
          <ul>{a.unknowns.map(u => <li key={u}>{u}</li>)}</ul>
        </div>
      )}

      {(actions.length > 0 || exportAction || signInAction) && (
        <div className="ad-actions" role="group" aria-label="What to do next">
          {signInAction && <Link className="btn primary" to="/investigate/signin" state={{ question: request.prompt ?? '' }}>{signInAction.label}</Link>}
          {exportAction && <button type="button" className="btn primary" disabled={downloading} onClick={() => void download()}>{downloading ? 'Preparing…' : exportAction.label}</button>}
          {actions.map(n => (
            <button key={n.label} type="button" className="btn" disabled={busy} onClick={() => onAsk(n.value)}>{n.label}</button>
          ))}
        </div>
      )}

      {downloadError && <p className="errbox" role="alert">{downloadError}</p>}

      <details className="ad-ev-inline">
        <summary>Sources and limits</summary>
        <EvidenceList evidence={a.evidence} />
      </details>

      <details className="ad-tech">
        <summary>Technical details</summary>
        <ul>
          <li>Request type: {a.requestType}</li>
          <li>How it was answered: {response.source}</li>
          <li>Catalogue version: {response.catalogueVersion}</li>
          {policy && <li>Scenario: {policy.scenarioId}</li>}
          {!!steps?.length && policy && <li>What the advisor checked: {steps.join('; ')}</li>}
        </ul>
        <p className="muted">View-only: the advisor reads summary facts and never changes anything.</p>
      </details>
    </article>
  )
}
