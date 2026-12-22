import { useConnectors, useSimulateConnection, useTenant } from '../api/hooks'
import type { ConnectorHealth } from '../api/types'
import { QueryBoundary } from '../components/QueryBoundary'

// What each source is, what we read from it, and what it unlocks, in plain language.
const INFO: [RegExp, { name: string; reads: string; unlocks: string }][] = [
  [/microsoft graph|entra/i, { name: 'Identity: who can sign in (Entra)', reads: 'User and admin accounts, sign-in rules, strong-sign-in (MFA) status.', unlocks: 'Admin protection, sign-in rules and the "Who can get in" score.' }],
  [/intune/i, { name: 'Company devices (Intune)', reads: 'Which laptops and phones exist, and whether they follow your rules.', unlocks: 'Device compliance and the "Company devices" score.' }],
  [/defender/i, { name: 'Attack detection (Defender)', reads: 'Security alerts, open incidents and which devices report in.', unlocks: 'Threat findings and the "Attack detection & response" score.' }],
  [/purview/i, { name: 'Sensitive data protection (Purview)', reads: 'Sensitivity labels and data loss prevention settings.', unlocks: 'The data-protection score and policies such as protecting files from AI tools.' }],
  [/azure/i, { name: 'Cloud infrastructure (Azure)', reads: 'Azure subscriptions and their security recommendations.', unlocks: 'The "Cloud infrastructure" score.' }],
]
const info = (c: string) => INFO.find(([re]) => re.test(c))?.[1] ?? { name: c, reads: 'Read-only security settings.', unlocks: 'Findings for this area.' }

const STATE: Record<string, { label: string; cls: string }> = {
  Healthy: { label: '✔ Connected', cls: 'ok' },
  Error: { label: '✖ Needs attention', cls: 'bad' },
  Mock: { label: '● Example data', cls: 'warn' },
  'Not connected': { label: '○ Not connected', cls: 'warn' },
}

function Card({ c }: { c: ConnectorHealth }) {
  const i = info(c.connector)
  const s = STATE[c.state] ?? STATE['Not connected']
  return (
    <li className={`plan-card ob-${c.state === 'Healthy' ? 'ok' : c.state === 'Error' ? 'bad' : 'warn'}`}>
      <div className="plan-head">
        <b>{i.name}</b>
        <span className={`${s.cls}`} style={{ marginLeft: 'auto', fontWeight: 700 }}>{s.label}</span>
      </div>
      <p className="muted"><b>What we read:</b> {i.reads}</p>
      <p className="muted"><b>What it unlocks:</b> {i.unlocks}</p>
      {c.lastCollection && <p className="muted">Last updated {new Date(c.lastCollection).toLocaleString()}</p>}
      {c.state === 'Error' && (
        <div className="errbox" role="alert">
          <b>What to do:</b> {c.errorMessage ?? 'Check the connection with your IT administrator.'}
          <div className="meta">Until this is fixed, this area shows example data instead of real findings.</div>
        </div>
      )}
    </li>
  )
}

export function Onboarding() {
  const q = useConnectors()
  const sim = useSimulateConnection()
  const tenant = useTenant()
  const demo = tenant.data?.syntheticData ?? false
  return (
    <>
      <section className="hero">
        <div>
          <h1>Connections: where our data comes from</h1>
          <p>
            HexaControl reads your security settings from Microsoft 365 with <b>read-only</b> access. It cannot create, change or delete anything.
            A one-time setup by an IT administrator is needed. After that, this page shows whether each source is healthy.
          </p>
        </div>
        {demo && <button className="btn primary" disabled={sim.isPending} onClick={() => sim.mutate()}>Try a sample connection</button>}
      </section>

      <QueryBoundary query={q}>
        {rows => {
          const ok = rows.filter(r => r.state === 'Healthy').length
          const bad = rows.filter(r => r.state === 'Error').length
          const anyOk = ok > 0
          const steps: [string, string, boolean][] = [
            ['Register your tenant', 'An administrator gives the app your Microsoft 365 tenant ID.', anyOk],
            ['Approve read-only access', 'An administrator consents to the minimum permissions, all read-only.', anyOk],
            ['Collect your settings', 'The app reads Graph and the security services listed below.', ok === rows.length],
            ['Score and find gaps', 'Settings are checked against best practice and scored.', anyOk],
            ['Review and plan', 'You see priorities, the advisor and the improvement plan.', anyOk],
          ]
          return (
            <>
              <section className="panel" style={{ marginTop: 14 }} aria-live="polite">
                <h2>{ok === rows.length ? 'Everything is connected' : `${ok} of ${rows.length} sources connected`}</h2>
                <p>
                  {bad > 0
                    ? `${bad} ${bad === 1 ? 'source needs' : 'sources need'} attention. Your results for ${bad === 1 ? 'that area are' : 'those areas are'} based on example data until it is fixed.`
                    : ok === rows.length ? 'All results come from your real tenant.' : 'Sources that are not connected show clearly labelled example data.'}
                </p>
                {demo && <p className="muted">This is a demonstration with synthetic data. No real tenant is connected.</p>}
              </section>

              <section className="panel" style={{ marginTop: 14 }}>
                <h2>Data sources</h2>
                <ul className="plan-list">{rows.map(c => <Card key={c.connector} c={c} />)}</ul>
              </section>

              <section className="panel" style={{ marginTop: 14 }} aria-label="Setup steps">
                <h2>Setup progress</h2>
                <ol className="ap-steps ob-steps">
                  {steps.map(([t, d, done], n) => (
                    <li key={t}>
                      <span className="plan-num" aria-hidden="true">{done ? '✔' : n + 1}</span>
                      <div><b>{t}</b> <span className="muted">{done ? '(done)' : '(to do)'}</span><p className="muted">{d}</p></div>
                    </li>
                  ))}
                </ol>
              </section>
            </>
          )
        }}
      </QueryBoundary>
    </>
  )
}
