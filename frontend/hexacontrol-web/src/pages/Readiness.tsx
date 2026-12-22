import { useReadiness, useValidate } from '../api/hooks'
import type { ReadinessRow, ReadinessState, Tone } from '../api/types'
import { QueryBoundary } from '../components/QueryBoundary'

const tone: Record<ReadinessState, Tone> = { Ready: 'ok', Partial: 'warn', Checking: 'warn', Gap: 'bad', Conflict: 'bad' }
const label: Record<ReadinessState, string> = {
  Ready: '✔ Ready', Partial: '▲ Partly ready', Checking: '… Not checked yet', Gap: '✖ Not ready', Conflict: '✖ Conflict',
}

// Plain-language meaning for each capability. Matched by name; unknown ones fall back to a generic line.
const MEANING: [RegExp, { name: string; why: string }][] = [
  [/conditional access/i, { name: 'Sign-in rules (Conditional Access)', why: 'The rules that decide who may sign in, from where, and on what device. Most new protections are built on these.' }],
  [/privileged.*mfa|mfa.*privileged/i, { name: 'Strong sign-in for administrators', why: 'Admin accounts can change everything. Without a second sign-in step, one stolen password can mean a full takeover.' }],
  [/defender endpoint|endpoint signal/i, { name: 'Threat detection on devices (Defender)', why: 'Devices that report to Defender can be watched for attacks. Unreported devices are blind spots.' }],
  [/intune.*compliance|device compliance/i, { name: 'Company devices meet your rules (Intune)', why: 'Shows how many devices follow your security rules, such as encryption and updates. Needed to safely block risky devices.' }],
  [/sensitivity label/i, { name: 'Labels for sensitive documents', why: 'Labels such as “Confidential” tell the system which files need protecting. Data protection rules cannot work without them.' }],
  [/licen[cs]e.*(entra|pim)/i, { name: 'Licence: privileged access management', why: 'Lets admins have powerful access only when they need it, not permanently.' }],
  [/licen[cs]e.*intune/i, { name: 'Licence: device management', why: 'Required to manage and secure company laptops and phones.' }],
  [/licen[cs]e.*defender/i, { name: 'Licence: threat protection', why: 'Required to detect and respond to attacks on devices.' }],
  [/dlp/i, { name: 'Data loss prevention', why: 'Stops sensitive information leaving the company by mistake, for example being pasted into public AI tools.' }],
  [/cloud app/i, { name: 'Control of cloud apps', why: 'Shows which online apps staff use, so risky or unapproved ones can be found.' }],
]
const meaning = (cap: string) => MEANING.find(([re]) => re.test(cap))?.[1] ?? { name: cap, why: 'A requirement that must be in place before this kind of protection can be switched on safely.' }
const isLicence = (r: ReadinessRow) => /^licen[cs]e/i.test(r.capability)

function Section({ title, hint, rows }: { title: string; hint: string; rows: ReadinessRow[] }) {
  if (rows.length === 0) return null
  return (
    <section className="panel" style={{ marginTop: 14 }}>
      <h2>{title}</h2>
      <p className="muted">{hint}</p>
      <div className="tablewrap">
        <table className="table">
          <caption className="sr-only">{title}</caption>
          <thead><tr><th>What we checked</th><th>What we found</th><th>Status</th><th>What to do next</th></tr></thead>
          <tbody>
            {rows.map(x => {
              const m = meaning(x.capability)
              return (
                <tr key={x.capability}>
                  <td><b>{m.name}</b><div className="muted">{m.why}</div></td>
                  <td>{x.observedState}</td>
                  <td className={tone[x.readiness]}><b>{label[x.readiness]}</b></td>
                  <td>{x.readiness === 'Ready' ? 'Nothing needed.' : x.action}</td>
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>
    </section>
  )
}

export function Readiness() {
  const q = useReadiness()
  const validate = useValidate()
  return (
    <>
      <section className="hero">
        <div>
          <h1>Are we ready to turn protections on?</h1>
          <p>Before we recommend a new security rule, we check that your Microsoft 365 has the licences, settings and devices it needs. Turning a rule on without these can lock staff out or simply not work.</p>
        </div>
        <button className="btn primary" disabled={validate.isPending} onClick={() => validate.mutate()}>
          {validate.isPending ? 'Checking…' : q.data?.validated ? 'Check again' : 'Run the check'}
        </button>
      </section>
      <QueryBoundary query={q}>
        {r => {
          const settings = r.rows.filter(x => !isLicence(x))
          const licences = r.rows.filter(isLicence)
          const notReady = r.rows.filter(x => x.readiness !== 'Ready' && x.readiness !== 'Checking')
          const next = notReady[0]
          return (
            <>
              <section className="panel" style={{ marginTop: 14 }} aria-live="polite">
                {!r.validated ? (
                  <>
                    <h2>Not checked yet</h2>
                    <p>Press <b>Run the check</b>. It only reads your settings, and nothing is changed. It takes a few seconds.</p>
                  </>
                ) : (
                  <>
                    <h2>{r.counters.readyPercent >= 80 ? 'Mostly ready' : r.counters.readyPercent >= 50 ? 'Partly ready' : 'Not ready yet'}: {r.counters.readyPercent}% of requirements are in place</h2>
                    <p>
                      {r.counters.prerequisiteGaps === 0 ? 'No requirements are missing. ' : `${r.counters.prerequisiteGaps} ${r.counters.prerequisiteGaps === 1 ? 'requirement is' : 'requirements are'} missing and should be fixed first. `}
                      {r.counters.conflicts === 0 ? 'No rules clash with each other.' : `${r.counters.conflicts} existing ${r.counters.conflicts === 1 ? 'rule clashes' : 'rules clash'} with the proposed protection and needs review.`}
                    </p>
                    {next && <p><b>Start here:</b> {meaning(next.capability).name}. {next.action}</p>}
                  </>
                )}
              </section>

              <section className="three" style={{ marginTop: 14 }}>
                <div className="panel"><h2>Ready</h2><div className="score ok">{r.validated ? `${r.counters.readyPercent}%` : '–'}</div>
                  <p className="muted">Share of requirements already in place.</p></div>
                <div className="panel"><h2>Missing requirements</h2><div className="score warn">{r.validated ? r.counters.prerequisiteGaps : '–'}</div>
                  <p className="muted">Licences, settings or devices to fix before turning protections on.</p></div>
                <div className="panel"><h2>Rule clashes</h2><div className="score bad">{r.validated ? r.counters.conflicts : '–'}</div>
                  <p className="muted">Existing rules that could cancel out or block the new one.</p></div>
              </section>

              <Section title="Security settings" hint="What is switched on in your tenant today." rows={settings} />
              <Section title="Licences" hint="What your Microsoft 365 plan includes. Without the licence, the feature can't be used." rows={licences} />
              <p className="muted" style={{ marginTop: 14 }}>
                {r.validated ? 'Status shown is from the last check.' : 'Status shows “Not checked yet” until you run the check.'} Findings come from your tenant where connected; areas not yet connected show clearly labelled examples.
              </p>
            </>
          )
        }}
      </QueryBoundary>
    </>
  )
}
