const STEPS = ['Investigate', 'Validate', 'Draft', 'Preview', 'Submit'] as const

/**
 * Where a change is in its journey. Everything up to Preview is read-only work the advisor has already done;
 * Submit is the only step a person takes, and it ends at "Waiting for approval": nothing is applied to the tenant.
 */
export function ChangeStepper({ submitted }: { submitted: boolean }) {
  const current = submitted ? STEPS.length : STEPS.indexOf('Submit')
  return (
    <div className="ad-stepper">
      <ol aria-label="Progress of this change">
        {STEPS.map((s, i) => {
          const state = i < current ? 'done' : i === current ? 'now' : 'todo'
          return (
            <li key={s} className={state} aria-current={state === 'now' ? 'step' : undefined}>
              <span className="ad-step-dot" aria-hidden="true">{state === 'done' ? '✓' : i + 1}</span>
              <span>{s}<span className="sr-only">{state === 'done' ? ' (done)' : state === 'now' ? ' (your turn)' : ''}</span></span>
            </li>
          )
        })}
      </ol>
      <p className="ad-step-note">
        {submitted
          ? <><b>Waiting for approval.</b> Nothing has changed in your tenant.</>
          : <>Next: send this for approval. <b>Nothing has changed in your tenant.</b></>}
      </p>
    </div>
  )
}
