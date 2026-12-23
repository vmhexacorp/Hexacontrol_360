import { beforeEach, describe, expect, it } from 'vitest'
import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter } from 'react-router-dom'
import { axe } from 'vitest-axe'
import { InvestigateSignIn } from './InvestigateSignIn'
import { mockRequest, resetMock } from '../api/mock'
import type { SignInStatus } from '../api/types'

// ENG-002 Phase 3: device, follow-ups, change draft. Invented people at example.com (mock layer).

const status: SignInStatus = {
  enabled: true, roleAllowed: true, defaultHalfWindowMinutes: 30, maxWindowDays: 7, maxEvents: 200, retentionDays: 30, apps: ['teams'], deviceCorrelation: true,
  followUps: [{ key: 'next', title: 'What happened next?' }, { key: 'same-error', title: 'Did the same error happen again?' }, { key: 'other-apps', title: 'Were other apps affected?' }, { key: 'policies', title: 'Which policies were involved?' }],
}

function wrap(ui: React.ReactNode) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  qc.setQueryData(['signin-status'], status)
  return render(<QueryClientProvider client={qc}><MemoryRouter>{ui}</MemoryRouter></QueryClientProvider>)
}

async function searchAlex() {
  await userEvent.type(await screen.findByLabelText('Person'), 'alex')
  await userEvent.click(screen.getByRole('button', { name: 'Find person' }))
  await userEvent.click(await screen.findByRole('button', { name: /^Alex Example/ }))
  await userEvent.click(screen.getByRole('button', { name: 'Search' }))
  return screen.findByRole('list', { name: /Sign-in timeline/ })
}

beforeEach(() => resetMock())

describe('Sign-in follow-ups, device and change draft', () => {
  it('checks the device: shows the Intune state, labels it as the state now, and passes axe', async () => {
    const { container } = wrap(<InvestigateSignIn />)
    const timeline = await searchAlex()
    await userEvent.click(within(timeline).getByRole('button', { name: /Failed/ }))
    await userEvent.click(await screen.findByRole('button', { name: 'Check the device' }))
    expect(await screen.findByText(/Intune reports this device as not compliant now/)).toBeInTheDocument()
    expect(screen.getByText(/may differ from the state at the time of the sign-in/)).toBeInTheDocument()
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })

  it('answers a follow-up from the case already read and says what it did not read', async () => {
    wrap(<InvestigateSignIn />)
    const timeline = await searchAlex()
    await userEvent.click(within(timeline).getByRole('button', { name: /Failed/ }))
    await userEvent.click(screen.getByRole('button', { name: 'What happened next?' }))
    expect(await screen.findByText(/After this sign-in:/)).toBeInTheDocument()
    expect(screen.getByText(/Nothing new was read from the tenant/)).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Which policies were involved?' }))
    expect(await screen.findByText(/Report-only results never explain a block/)).toBeInTheDocument()
  })

  it('asks for a selection before a question that needs one', async () => {
    wrap(<InvestigateSignIn />)
    await searchAlex()                                                            // several match, none picked
    await userEvent.click(screen.getByRole('button', { name: 'What happened next?' }))
    expect(await screen.findByRole('alert')).toHaveTextContent(/Choose a sign-in first/)
  })

  it('offers a change draft only after a diagnosis, previews it without naming anyone, then submits it', async () => {
    wrap(<InvestigateSignIn />)
    const timeline = await searchAlex()
    expect(screen.queryByRole('button', { name: 'Create change draft' })).not.toBeInTheDocument()
    expect(screen.getByText(/Analyse a sign-in first/)).toBeInTheDocument()

    await userEvent.click(within(timeline).getByRole('button', { name: /Failed/ }))
    await userEvent.click(screen.getByRole('button', { name: 'Analyse this sign-in' }))
    await screen.findByRole('region', { name: 'What happened' })
    expect(screen.queryByRole('button', { name: 'Submit for approval' })).not.toBeInTheDocument()   // preview first

    await userEvent.click(screen.getByRole('button', { name: 'Create change draft' }))
    const draft = (await screen.findByText(/Recommendation only. Nothing is changed in your tenant/)).closest('.si-draft')!
    expect(draft).not.toHaveTextContent('Alex')
    expect(draft).toHaveTextContent('Sign-in follow-up')

    await userEvent.click(screen.getByRole('button', { name: 'Submit for approval' }))
    expect(await screen.findByText(/Sent for approval/)).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Open approvals' })).toHaveAttribute('href', '/approval')
  })

  it('the mock mirrors the server: foreign or unknown ids and unknown questions are refused', async () => {
    const c = await mockRequest<{ caseId: string }>('POST', '/investigations/signin/search', { subjectUserId: 'a1e4c000-0000-4000-8000-000000000001', date: '2026-12-21' })
    const base = `/investigations/signin/${c.caseId}`
    await expect(Promise.resolve().then(() => mockRequest('POST', `${base}/followup`, { key: 'tell me everything' }))).rejects.toMatchObject({ status: 400 })
    await expect(Promise.resolve().then(() => mockRequest('POST', `${base}/change-draft`, { submit: false }))).rejects.toMatchObject({ status: 400 })
    await expect(Promise.resolve().then(() => mockRequest('GET', `/investigations/signin/events/9999/device?caseId=${c.caseId}`))).rejects.toMatchObject({ status: 404 })
    await expect(Promise.resolve().then(() => mockRequest('POST', '/investigations/signin/ffffffffffffffffffffffff/followup', { key: 'policies' }))).rejects.toMatchObject({ status: 404 })
  })
})
