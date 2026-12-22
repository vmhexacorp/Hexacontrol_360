import { beforeEach, describe, expect, it } from 'vitest'
import { fireEvent, render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter } from 'react-router-dom'
import { axe } from 'vitest-axe'
import { InvestigateSignIn } from './InvestigateSignIn'
import { Advisor } from './Advisor'
import { mockRequest, resetMock } from '../api/mock'
import type { SignInStatus } from '../api/types'

// ENG-002 Phase 1 screen. Invented people at example.com (mock layer). Nothing is read from a tenant.

const status = (over: Partial<SignInStatus> = {}): SignInStatus =>
  ({ enabled: true, roleAllowed: true, defaultHalfWindowMinutes: 30, maxWindowDays: 7, maxEvents: 200, retentionDays: 30, apps: ['teams'], ...over })

function wrap(ui: React.ReactNode, seed?: SignInStatus) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  if (seed) qc.setQueryData(['signin-status'], seed)
  return render(<QueryClientProvider client={qc}><MemoryRouter>{ui}</MemoryRouter></QueryClientProvider>)
}

async function findPerson(name: string, pick?: RegExp) {
  await userEvent.type(await screen.findByLabelText('Person'), name)
  await userEvent.click(screen.getByRole('button', { name: 'Find person' }))
  if (pick) await userEvent.click(await screen.findByRole('button', { name: pick }))
}

beforeEach(() => resetMock())

describe('Sign-in investigation screen', () => {
  it('finds a person, searches, shows the timeline and the exact policy evidence, and passes the accessibility scan', async () => {
    const { container } = wrap(<InvestigateSignIn />)
    await findPerson('alex')
    expect(await screen.findByText('Several people match. Choose one.')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: /^Alex Example/ }))
    expect(screen.getByText(/Chosen:/)).toBeInTheDocument()

    fireEvent.change(screen.getByLabelText('Time (optional)'), { target: { value: '10:30' } })
    await userEvent.selectOptions(screen.getByLabelText('App'), 'teams')
    expect(screen.getByText(/Will search: Alex Example/)).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Search' }))

    expect(await screen.findByText(/^Searching: Alex Example/)).toBeInTheDocument()
    const timeline = screen.getByRole('list', { name: /Sign-in timeline/ })
    expect(within(timeline).getAllByRole('button')).toHaveLength(3)                  // the Outlook sign-in is filtered out
    expect(within(timeline).getByText(/Interrupted/)).toBeInTheDocument()             // an MFA prompt is not shown as a failure
    expect(screen.getByText('Several sign-ins match. Pick one to see its evidence.')).toBeInTheDocument()

    await userEvent.click(within(timeline).getByRole('button', { name: /Failed/ }))
    expect(await screen.findByText('Require compliant device (example)')).toBeInTheDocument()
    expect(screen.getByText('compliantDevice')).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: /Report-only policies/ })).toBeInTheDocument()
    expect(screen.getByText('Report-only: block unknown locations (example)')).toBeInTheDocument()
    expect(screen.getByText(/Diagnosis:/).closest('p')).toHaveTextContent('not available in this release')
    expect(screen.queryByRole('button', { name: /export|draft|approval/i })).not.toBeInTheDocument()   // later-sprint buttons stay hidden

    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })

  it('works with the keyboard: Enter on a timeline entry selects it', async () => {
    wrap(<InvestigateSignIn />)
    await findPerson('priya')                                                         // one match: chosen for you
    expect(await screen.findByText(/Chosen:/)).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Search' }))
    const only = await within(await screen.findByRole('list', { name: /Sign-in timeline/ })).findByRole('button')
    expect(only).toHaveAttribute('aria-pressed', 'true')                              // a single match is selected for you
    expect(await screen.findByText('Invalid username or password.')).toBeInTheDocument()
    expect(screen.getByText('No Conditional Access policy applied to this sign-in.')).toBeInTheDocument()   // a wrong password is not a policy
    only.focus()
    await userEvent.keyboard('{Enter}')
    expect(only).toHaveAttribute('aria-pressed', 'true')
  })

  it('asks one question when something is missing', async () => {
    wrap(<InvestigateSignIn />)
    await userEvent.click(await screen.findByRole('button', { name: 'Search' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Which person is this about?')
  })

  it('treats a person outside the assigned scope exactly like a person who does not exist', async () => {
    wrap(<InvestigateSignIn />)
    await findPerson('morgan')
    const a = await screen.findByText(/No matching person among the people you may investigate/)
    expect(screen.queryByText(/Morgan/)).not.toBeInTheDocument()
    expect(a).toBeInTheDocument()
    await expect(mockRequest('POST', '/investigations/signin/search', { subjectUserId: 'a1e4c000-0000-4000-8000-000000000005', date: '2026-12-21' }))
      .rejects.toMatchObject({ status: 403 })
    await expect(mockRequest('POST', '/investigations/signin/search', { subjectUserId: 'a1e4c000-0000-4000-8000-0000000000ff', date: '2026-12-21' }))
      .rejects.toMatchObject({ status: 403, problem: { detail: 'You cannot investigate this person.' } })
  })

  it('shows "no events" as neutral, never as a success, and lists what the search cannot see', async () => {
    wrap(<InvestigateSignIn />)
    await findPerson('sam')
    await userEvent.click(await screen.findByRole('button', { name: 'Search' }))
    expect(await screen.findByText(/No sign-in events were found for these filters/)).toBeInTheDocument()
    expect(screen.getByText('No events found')).toBeInTheDocument()
    expect(screen.queryByText(/Complete evidence/)).not.toBeInTheDocument()
    expect(screen.getByText(/does not mean the person had no problem/)).toBeInTheDocument()
    expect(screen.getByText(/Only interactive sign-ins are included/)).toBeInTheDocument()
  })

  it('shows partial evidence and names no policy when Microsoft did not return the policy list', async () => {
    wrap(<InvestigateSignIn />)
    await findPerson('casey')
    await userEvent.click(await screen.findByRole('button', { name: 'Search' }))
    expect(await screen.findByText(/Partial evidence/)).toBeInTheDocument()
    expect(screen.getByText(/did not return which Conditional Access policies applied for 1 of 1/)).toBeInTheDocument()
    expect(await screen.findByText(/so none is named/)).toBeInTheDocument()
    expect(screen.queryByText(/Require compliant device/)).not.toBeInTheDocument()
  })

  it('says a throttled read is partial and offers a retry', async () => {
    wrap(<InvestigateSignIn />)
    await findPerson('riley')
    await userEvent.click(await screen.findByRole('button', { name: 'Search' }))
    expect(await screen.findByText(/Microsoft slowed the reading. This is partial/)).toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Try again' }).length).toBeGreaterThan(0)
  })

  it('says plainly when the feature is off or the role is not allowed, and shows no form', async () => {
    const off = wrap(<InvestigateSignIn />, status({ enabled: false }))
    expect(await screen.findByText('Not switched on')).toBeInTheDocument()
    expect(screen.queryByLabelText('Person')).not.toBeInTheDocument()
    off.unmount()
    wrap(<InvestigateSignIn />, status({ roleAllowed: false }))
    expect(await screen.findByText('Your role cannot use this')).toBeInTheDocument()
    expect(screen.queryByLabelText('Person')).not.toBeInTheDocument()
  })

  it('treats names from Microsoft as plain text', async () => {
    wrap(<InvestigateSignIn />)
    await findPerson('alex', /^Alex Example/)
    await userEvent.click(screen.getByRole('button', { name: 'Search' }))
    const timeline = await screen.findByRole('list', { name: /Sign-in timeline/ })
    expect(timeline.querySelector('script, img, a')).toBeNull()
  })
})

describe('Link from the Advisor', () => {
  it('appears when the feature is on and the role may use it, and not otherwise', async () => {
    const on = wrap(<Advisor />, status())
    expect(await screen.findByRole('link', { name: 'Open the sign-in investigation screen' })).toHaveAttribute('href', '/investigate/signin')
    on.unmount()
    wrap(<Advisor />, status({ enabled: false }))
    await screen.findByRole('heading', { name: /Start here/ })
    expect(screen.queryByRole('link', { name: 'Open the sign-in investigation screen' })).not.toBeInTheDocument()
  })
})
