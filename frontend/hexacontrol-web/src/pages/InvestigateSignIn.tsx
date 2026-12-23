import { useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { Link, useLocation } from 'react-router-dom'
import { ApiError } from '../api/client'
import { exportSignIn, useSignInAnalyze, useSignInInterpret, useSignInLookup, useSignInSearch, useSignInStatus } from '../api/hooks'
import type { SignInCase, SignInDiagnosis, SignInExportFormat, SignInReading, SignInSearchRequest, SignInStatus, SignInUser } from '../api/types'
import { QueryBoundary } from '../components/QueryBoundary'
import { DiagnosisPanel } from '../components/signin/DiagnosisPanel'
import { EventPanel } from '../components/signin/EventPanel'
import { EvidenceBadge, noticeFor } from '../components/signin/bits'
import { ChangeDraftPanel, DeviceCheck, FollowUps } from '../components/signin/Phase3Panels'
import { Timeline } from '../components/signin/Timeline'

const today = () => new Date().toLocaleDateString('en-CA')   // yyyy-mm-dd in the browser's zone
const browserZone = () => { try { return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC' } catch { return 'UTC' } }
const label = (a: string) => a.charAt(0).toUpperCase() + a.slice(1)

/** Plain-language message for a failed call. A person who is out of scope and one who does not exist look the same on purpose. */
function problemText(e: unknown): string {
  if (e instanceof ApiError) {
    if (e.status === 403) return 'You cannot investigate this person. They may be outside the people you are assigned, or may not exist.'
    if (e.status === 404) return 'Sign-in investigation is not available right now.'
    if (e.status === 429) return 'Too many searches in a short time. Wait a minute and try again.'
    if (e.status === 400) return e.problem?.detail ?? 'Check the details you entered.'
  }
  return 'The search could not be completed. Please try again.'
}

function Screen({ status, initialQuestion }: { status: SignInStatus; initialQuestion: string }) {
  const lookup = useSignInLookup()
  const search = useSignInSearch()
  const interpret = useSignInInterpret()
  const analyze = useSignInAnalyze()
  const [question, setQuestion] = useState(initialQuestion)
  const [reading, setReading] = useState<SignInReading | null>(null)
  const [diag, setDiag] = useState<SignInDiagnosis | null>(null)
  const [includeLocation, setIncludeLocation] = useState(false)
  const [exportMsg, setExportMsg] = useState<string | null>(null)
  const [query, setQuery] = useState('')
  const [subject, setSubject] = useState<SignInUser | null>(null)
  const [date, setDate] = useState(today())
  const [time, setTime] = useState('')
  const [half, setHalf] = useState(status.defaultHalfWindowMinutes)
  const [zone, setZone] = useState(browserZone())
  const [app, setApp] = useState('')
  const [corr, setCorr] = useState('')
  const [ask, setAsk] = useState<string | null>(null)
  const [kase, setKase] = useState<SignInCase | null>(null)
  const [selected, setSelected] = useState<string | null>(null)
  const last = useRef<SignInSearchRequest | null>(null)

  const find = (e: FormEvent) => {
    e.preventDefault()
    setSubject(null)
    if (query.trim().length < 2) { setAsk('Type at least 2 letters of the person\'s name or sign-in name.'); return }
    setAsk(null)
    lookup.mutate(query.trim(), { onSuccess: r => { if (r.users.length === 1) setSubject(r.users[0]) } })
  }

  const run = (req: SignInSearchRequest) => {
    last.current = req
    setDiag(null); setExportMsg(null)
    search.mutate(req, { onSuccess: c => { setKase(c); setSelected(c.selectedSignInIds[0] ?? null) } })
  }

  const submit = (e: FormEvent) => {
    e.preventDefault()
    // One missing thing at a time, as a question.
    if (!subject) { setAsk('Which person is this about? Find them above and choose one.'); return }
    if (!date) { setAsk('Which date should I look at?'); return }
    setAsk(null)
    run({
      subjectUserId: subject.id, date, time: time || null, halfWindowMinutes: time ? half : null,
      timeZone: zone || 'UTC', app: app || null, correlationId: corr.trim() || null,
    })
  }

  // Reads the question into the fields below. Nothing is searched until the person presses Search.
  const readQuestion = (e?: FormEvent) => {
    e?.preventDefault()
    if (question.trim().length < 3) { setAsk('Type your question first, for example: Why was Alex Example blocked from Teams yesterday?'); return }
    setAsk(null)
    interpret.mutate({ question: question.trim(), timeZone: zone || 'UTC' }, {
      onSuccess: r => {
        setReading(r)
        if (r.date) setDate(r.date)
        setTime(r.time ?? '')
        setApp(r.app ?? '')
        if (r.person) { setQuery(r.person); setSubject(null); lookup.mutate(r.person, { onSuccess: l => { if (l.users.length === 1) setSubject(l.users[0]) } }) }
      },
    })
  }

  const analyse = (ids: string[]) => {
    if (!kase || ids.length === 0) return
    analyze.mutate({ caseId: kase.caseId, signInIds: ids }, { onSuccess: setDiag })
  }

  const doExport = async (format: SignInExportFormat) => {
    if (!kase) return
    setExportMsg(null)
    try {
      const { blob, filename } = await exportSignIn(kase.caseId, format, includeLocation)
      const url = URL.createObjectURL(blob)
      if (format === 'print') {
        window.open(url, '_blank', 'noopener')
        setTimeout(() => URL.revokeObjectURL(url), 60_000)
      } else {
        const a = document.createElement('a')
        a.href = url; a.download = filename
        document.body.appendChild(a); a.click(); a.remove()
        URL.revokeObjectURL(url)
      }
      setExportMsg(`${format.toUpperCase()} file ready${includeLocation ? ', with IP address and location' : ' (IP address and location left out)'}.`)
    } catch (e) {
      setExportMsg(e instanceof ApiError && e.status === 404 ? 'This case has expired. Search again, then export.' : 'The file could not be made. Please try again.')
    }
  }

  const notice = kase ? noticeFor(kase) : null
  const will = subject
    ? `${subject.displayName}, ${date}${time ? ` around ${time} (±${half} min)` : ' (whole day)'}, ${zone || 'UTC'}, ${app ? label(app) : 'all apps'}`
    : null

  return (
    <>
      <section className="panel si-form" aria-label="What to look for">
        <form onSubmit={readQuestion} className="si-row" aria-label="Question">
          <label>Ask in your own words
            <input value={question} onChange={e => setQuestion(e.target.value)} placeholder="Why was Alex Example blocked from Teams yesterday around 10:30?" autoComplete="off" maxLength={300} />
          </label>
          <button type="submit" className="btn" disabled={interpret.isPending}>{interpret.isPending ? 'Reading…' : 'Read it'}</button>
        </form>
        <div aria-live="polite">
          {interpret.isError && <p className="errbox" role="alert">{problemText(interpret.error)}</p>}
          {reading && <p className="si-understood">{reading.understood}</p>}
        </div>
        <p className="muted">Find a person, then choose the day and, if you know it, the time. Read-only: this screen only reads Microsoft's sign-in records.</p>
        <form onSubmit={find} className="si-row" aria-label="Find a person">
          <label>Person
            <input value={query} onChange={e => setQuery(e.target.value)} placeholder="Name or sign-in name" autoComplete="off" />
          </label>
          <button type="submit" className="btn" disabled={lookup.isPending}>{lookup.isPending ? 'Looking…' : 'Find person'}</button>
        </form>
        <div aria-live="polite">
          {lookup.isError && <p className="errbox" role="alert">The person search failed. {problemText(lookup.error)}</p>}
          {lookup.data && lookup.data.users.length === 0 && <p className="muted">{lookup.data.notes[0] ?? 'No match.'}</p>}
          {lookup.data && lookup.data.state !== 'ok' && <p className="si-warn">Microsoft could not be asked: {lookup.data.state}{lookup.data.missingPermissions.length ? ` (missing ${lookup.data.missingPermissions.join(', ')})` : ''}.</p>}
          {lookup.data && lookup.data.users.length > 1 && !subject && <p>Several people match. Choose one.</p>}
        </div>
        {lookup.data && lookup.data.users.length > 1 && (
          <ul className="si-people" aria-label="People that match">
            {lookup.data.users.map(u => (
              <li key={u.id}>
                <button type="button" aria-pressed={subject?.id === u.id} onClick={() => setSubject(u)}>
                  {u.displayName} <span className="muted">{u.userPrincipalName}</span>
                </button>
              </li>
            ))}
          </ul>
        )}
        {subject && <p className="si-chosen">Chosen: <b>{subject.displayName}</b> <span className="muted">{subject.userPrincipalName}</span></p>}

        <form onSubmit={submit} aria-label="Search sign-ins">
          <div className="si-grid">
            <label>Date<input type="date" value={date} onChange={e => setDate(e.target.value)} /></label>
            <label>Time (optional)<input type="time" value={time} onChange={e => setTime(e.target.value)} /></label>
            <label>Minutes either side<input type="number" min={1} max={720} value={half} disabled={!time} onChange={e => setHalf(Number(e.target.value))} /></label>
            <label>Time zone<input list="si-zones" value={zone} onChange={e => setZone(e.target.value)} /></label>
            <label>App
              <select className="select" value={app} onChange={e => setApp(e.target.value)}>
                <option value="">All apps</option>
                {status.apps.map(a => <option key={a} value={a}>{label(a)}</option>)}
              </select>
            </label>
            <label>Correlation ID (optional)<input value={corr} onChange={e => setCorr(e.target.value)} autoComplete="off" /></label>
          </div>
          <datalist id="si-zones">{['UTC', 'Europe/London', 'Europe/Paris', 'America/New_York', 'America/Los_Angeles', 'Asia/Kolkata', 'Asia/Singapore', 'Australia/Sydney', browserZone()].map(z => <option key={z} value={z} />)}</datalist>
          {will && <p className="muted si-will">Will search: {will}. Leave the time empty to search the whole day (up to {status.maxWindowDays} days per search).</p>}
          {ask && <p className="si-ask" role="alert">{ask}</p>}
          <div className="si-actions">
            <button type="submit" className="btn primary" disabled={search.isPending}>{search.isPending ? 'Searching…' : 'Search'}</button>
            {kase && last.current && <button type="button" className="btn" disabled={search.isPending} onClick={() => run(last.current!)}>Refresh evidence</button>}
          </div>
        </form>
      </section>

      {search.isError && <div className="errbox" role="alert">{problemText(search.error)} <button className="btn" type="button" onClick={() => last.current && run(last.current)}>Try again</button></div>}
      {search.isPending && <div className="loading-panel" role="status" aria-label="Loading"><span className="spinner" aria-hidden="true" /> <b>Reading sign-in records…</b></div>}

      {kase && !search.isPending && (
        <section className={`si-result${selected ? ' has-selected' : ''}`} aria-label="Search result">
          <div className="panel" role="status" aria-live="polite">
            <p className="si-scope"><b>{kase.interpretedScope}</b></p>
            <p><EvidenceBadge c={kase} /> <span className="muted">{kase.events.length} sign-in{kase.events.length === 1 ? '' : 's'} shown{kase.truncated ? ` (cut off at ${status.maxEvents})` : ''}</span></p>
            {notice && (
              <div className={`si-notice si-${notice.tone}`}>
                <b>{notice.title}.</b> {notice.text}
                {notice.retry && last.current && <> <button type="button" className="btn" onClick={() => run(last.current!)}>Try again</button></>}
              </div>
            )}
          </div>

          <div className="si-cols">
            <div className="panel si-col-timeline">
              <h2>Timeline</h2>
              {kase.events.length === 0
                ? <p className="muted">No sign-ins to list.</p>
                : <>
                    <Timeline events={kase.events} zone={kase.timeZone} selected={selected} onSelect={setSelected} />
                    {!selected && kase.events.length > 1 && <p className="muted">Several sign-ins match. Pick one to see its evidence.</p>}
                  </>}
            </div>
            <div className="panel si-col-event">
              {selected
                ? <><EventPanel caseId={kase.caseId} eventId={selected} zone={kase.timeZone} /><DeviceCheck key={selected} caseId={kase.caseId} signInId={selected} /></>
                : <><h3>Selected sign-in</h3><p className="muted">Nothing is selected yet.</p></>}
            </div>
            <div className="panel si-col-what">
              <h2>What we know</h2>
              <div className="si-actions">
                <button type="button" className="btn primary" disabled={!selected || analyze.isPending} onClick={() => selected && analyse([selected])}>Analyse this sign-in</button>
                <button type="button" className="btn" disabled={kase.events.length === 0 || analyze.isPending} onClick={() => analyse(kase.events.map(e => e.id))}>Analyse all {kase.events.length}</button>
              </div>
              {analyze.isPending && <p role="status"><span className="spinner" aria-hidden="true" /> Working it out…</p>}
              {analyze.isError && <p className="errbox" role="alert">{problemText(analyze.error)}</p>}
              {diag
                ? <DiagnosisPanel d={diag} />
                : <p className="muted">Choose a sign-in, then press Analyse. The answer says what the records show and how sure we are.</p>}
              <FollowUps caseId={kase.caseId} selected={selected} status={status} />
              <ChangeDraftPanel key={kase.caseId} caseId={kase.caseId} ready={!!diag} />
              <h3>Limits of this search</h3>
              <ul className="si-limits">{kase.limitations.map(l => <li key={l}>{l}</li>)}</ul>
              {kase.missingPermissions.length > 0 && <p className="si-warn">Missing permission: {kase.missingPermissions.join(', ')}</p>}
              <h3>Save this case</h3>
              <label className="si-check"><input type="checkbox" checked={includeLocation} onChange={e => setIncludeLocation(e.target.checked)} /> Include IP address and location</label>
              <div className="si-actions" role="group" aria-label="Export">
                <button type="button" className="btn" onClick={() => void doExport('json')}>JSON</button>
                <button type="button" className="btn" onClick={() => void doExport('csv')}>CSV</button>
                <button type="button" className="btn" onClick={() => void doExport('print')}>Print view</button>
              </div>
              <div aria-live="polite">{exportMsg && <p className="muted">{exportMsg}</p>}</div>
              <p className="muted si-note">Read-only. Nothing in your tenant was changed.</p>
            </div>
          </div>
        </section>
      )}
    </>
  )
}

export function InvestigateSignIn() {
  const status = useSignInStatus()
  // The chat hands the question over in router state, not in the address bar.
  const q = (useLocation().state as { question?: unknown } | null)?.question
  const initialQuestion = typeof q === 'string' ? q.slice(0, 300) : ""
  return (
    <>
      <section className="panel">
        <h1>Investigate a sign-in problem</h1>
        <p className="muted"><Link to="/advisor">Back to the Policy Advisor</Link></p>
      </section>
      <QueryBoundary query={status} label="Checking access…">
        {s => !s.enabled
          ? <section className="panel" role="status"><h2>Not switched on</h2><p>Sign-in investigation is not enabled for this tenant. A Product Owner must approve it before it can be used.</p></section>
          : !s.roleAllowed
            ? <section className="panel" role="status"><h2>Your role cannot use this</h2><p>Investigating a person's sign-ins needs the Consultant or Product Admin role.</p></section>
            : <Screen status={s} initialQuestion={initialQuestion} />}
      </QueryBoundary>
    </>
  )
}
