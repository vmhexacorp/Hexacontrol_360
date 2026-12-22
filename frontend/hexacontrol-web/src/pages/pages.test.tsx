import { describe, expect, it } from 'vitest'
import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { axe } from 'vitest-axe'
import { Executive } from './Executive'
import { Advisor } from './Advisor'
import { AdvisorOutput } from '../components/AdvisorOutput'
import { GuidanceSources, safeMicrosoftUrl } from '../components/GuidanceSources'
import { Approval } from './Approval'
import { Readiness } from './Readiness'
import { mockRequest, resetMock } from '../api/mock'
import type { AdvisorResult } from '../api/types'

function wrap(ui: React.ReactNode) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={qc}><MemoryRouter>{ui}</MemoryRouter></QueryClientProvider>,
  )
}

describe('Executive', () => {
  it('shows the seeded score, and opens a drill-down', async () => {
    const { container } = wrap(<Executive />)
    expect(await screen.findByRole('heading', { name: /overall security is/i })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Analyse' })).not.toBeInTheDocument()
    expect((await screen.findAllByText('72')).length).toBeGreaterThan(0)
    expect(screen.getByText('Top risks to the business')).toBeInTheDocument()

    const entra = await screen.findByRole('button', { name: /^Who can get in/ })
    await userEvent.click(entra)
    const dialog = await screen.findByRole('region', { name: /what we found/i })
    expect(within(dialog).getByText(/11 permanent privileged-role assignments/)).toBeInTheDocument()

    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })
})

describe('Advisor', () => {
  it('analyses PA-01 and shows readiness, admin review and draft output', async () => {
    wrap(<Advisor />)
    await userEvent.click(await screen.findByRole('button', { name: /Protect data from AI/ }))
    expect(await screen.findByText(/Readiness 82% · 3 prerequisites · 1 policy conflict/)).toBeInTheDocument()
    expect(screen.getByText(/Admin review required/)).toBeInTheDocument()

    expect(await screen.findByText('DRAFT, NOT DEPLOYED')).toBeInTheDocument()
    expect(await screen.findByText(/113 devices ready; 13 need remediation/)).toBeInTheDocument()
  })

  it('keeps a conversation: shows the user line, then lists supported scenarios for an unsupported request', async () => {
    wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.clear(box)
    await userEvent.type(box, 'Delete all mailboxes')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findByText(/Outside the supported catalogue/)).toBeInTheDocument()
    expect(screen.getByText('Delete all mailboxes')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Protect data from AI' })).toBeInTheDocument()
    expect(box).toHaveValue('')   // cleared for the follow-up
  })

  it('has no accessibility violations before and after a recommendation', async () => {
    const { container } = wrap(<Advisor />)
    await screen.findByRole('button', { name: /Protect data from AI/ })
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
    await userEvent.click(screen.getByRole('button', { name: /Protect data from AI/ }))
    await screen.findByText(/Readiness 82%/)
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })

  it('opens with what needs attention in the tenant and plans it on click', async () => {
    wrap(<Advisor />)
    expect(await screen.findByText('Needs your attention')).toBeInTheDocument()
    await userEvent.click(await screen.findByRole('button', { name: /Privileged identity protection/ }))
    expect(await screen.findByText(/Plan updated on the right: PA-02/)).toBeInTheDocument()
  })

  it('refuses to send text that looks like a secret', async () => {
    const { container } = wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'my client_secret = abcd1234efgh5678')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findByText(/looks like it contains a password, key or token/i)).toBeInTheDocument()
    expect(container.querySelector('.ad-msg')).toBeNull()   // never entered the conversation, so never sent
    expect(box).toHaveValue('my client_secret = abcd1234efgh5678')   // kept so the admin can edit it
  })
})

describe('AdvisorOutput narrative', () => {
  it('shows the AI-written explanation first, keeps the catalogue text and facts verifiable', async () => {
    const result = await mockRequest<AdvisorResult>('POST', '/advisor/analyse', { scenarioId: 'PA-02', scope: 'finance', mode: 'audit-only' })
    const narrative = {
      summary: 'ignored here',
      items: [{ controlId: 'ENT-AUTH-01', text: 'Tailored: start with the four admins that lack phishing-resistant methods.' }],
      risks: ['Break-glass accounts must stay excluded.'],
      nextSteps: ['Run report-only first.'],
    }
    const withIds = { ...result, recommendations: result.recommendations.map((r, i) => ({ ...r, controlId: ['ENT-AUTH-01', 'INT-CMP-01', 'DEF-ID-01'][i] })) }
    wrap(<AdvisorOutput result={withIds} request={{ scope: 'finance', mode: 'audit-only' }} narrative={narrative} />)
    expect(screen.getByText(/Tailored: start with the four admins/)).toBeInTheDocument()
    expect(screen.getByText('Catalogue control text')).toBeInTheDocument()   // original text stays reachable
    expect(screen.getByText('Break-glass accounts must stay excluded.')).toBeInTheDocument()
    expect(screen.getByText('Run report-only first.')).toBeInTheDocument()
    expect(screen.getByText(/Admin review required/)).toBeInTheDocument()
  })
})

describe('GuidanceSources', () => {
  it('links only https microsoft.com pages, with noopener, and shows anything else as plain text', () => {
    render(<GuidanceSources sources={[
      { id: 'a', title: 'Good page', url: 'https://learn.microsoft.com/en-us/entra/x' },
      { id: 'b', title: 'Script page', url: 'javascript:alert(1)' },
      { id: 'c', title: 'Plain http page', url: 'http://learn.microsoft.com/x' },
      { id: 'd', title: 'Lookalike page', url: 'https://learn.microsoft.com.evil.example/x' },
      { id: 'e', title: 'Credentials page', url: 'https://user:pw@learn.microsoft.com/x' },
    ]} />)
    const good = screen.getByRole('link', { name: 'Good page' })
    expect(good).toHaveAttribute('rel', 'noopener noreferrer')
    expect(good).toHaveAttribute('target', '_blank')
    expect(screen.getAllByRole('link')).toHaveLength(1)
    for (const t of ['Script page', 'Plain http page', 'Lookalike page', 'Credentials page']) expect(screen.getByText(t)).toBeInTheDocument()
    expect(safeMicrosoftUrl('not a url')).toBeNull()
  })
})

describe('Approval flow', () => {
  it('sends a plan for approval, then approves it, and shows both in the audit trail', async () => {
    resetMock()
    const result = await mockRequest<AdvisorResult>('POST', '/advisor/analyse', { scenarioId: 'PA-01', scope: 'finance', mode: 'report-only' })
    const adv = wrap(<AdvisorOutput result={result} request={{ scenarioId: 'PA-01', scope: 'finance', mode: 'report-only' }} />)
    await userEvent.click(screen.getByRole('button', { name: 'Send for approval' }))
    await userEvent.type(screen.getByLabelText(/note for the approver/i), 'Pilot for Finance')
    await userEvent.click(screen.getByRole('button', { name: 'Submit request' }))
    expect(await screen.findByText(/Sent for approval as CR-0001/)).toBeInTheDocument()
    adv.unmount()

    const { container } = wrap(<Approval />)
    const card = await screen.findByRole('article', { name: /CR-0001/ })
    expect(within(card).getByText(/Waiting for decision/)).toBeInTheDocument()
    expect(within(card).getByText('Pilot for Finance')).toBeInTheDocument()
    // Request change needs a real comment.
    expect(within(card).getByRole('button', { name: 'Request change' })).toBeDisabled()
    await userEvent.click(within(card).getByRole('button', { name: 'Approve' }))
    expect((await screen.findAllByText(/No production change performed/)).length).toBeGreaterThan(0)
    expect((await screen.findAllByText('Submitted')).length).toBeGreaterThan(0)
    expect(await screen.findByText(/Audit trail verified/)).toBeInTheDocument()
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })

  it('rejects a second decision on the same request', async () => {
    resetMock()
    await mockRequest('POST', '/changes', { scenarioId: 'PA-01', scope: 'finance', mode: 'report-only' })
    await mockRequest('POST', '/changes/CR-0001/decision', { decision: 'approve' })
    await expect(mockRequest('POST', '/changes/CR-0001/decision', { decision: 'approve' })).rejects.toBeTruthy()
  })
})

describe('Example data note', () => {
  it('tells admins when the selected group is only sample data, without the raw setting in the dropdown', async () => {
    wrap(<Advisor />)
    expect(await screen.findByText(/Using example data for this group/)).toBeInTheDocument()
    expect(screen.getByText('Graph:ScopeGroups:finance')).toBeInTheDocument()
    expect(screen.getByRole('option', { name: 'Finance users · 126' })).toBeInTheDocument()
  })
})

describe('Readiness', () => {
  it('explains each check in plain language and summarises after validation', async () => {
    resetMock()
    const { container } = wrap(<Readiness />)
    expect(await screen.findByRole('heading', { name: /are we ready to turn protections on/i })).toBeInTheDocument()
    expect(await screen.findByText('Not checked yet')).toBeInTheDocument()
    expect(screen.getByText('Sign-in rules (Conditional Access)')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Run the check' }))
    expect(await screen.findByText(/of requirements are in place/)).toBeInTheDocument()
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })
})

describe('Plan', () => {
  it('groups by urgency, explains why, and filters by risk', async () => {
    resetMock()
    const { Plan } = await import('./Plan')
    const { container } = wrap(<Plan />)
    expect(await screen.findByRole('heading', { name: /what to fix first/i })).toBeInTheDocument()
    expect(await screen.findByText(/Start here:/)).toBeInTheDocument()
    expect(screen.getByRole('region', { name: 'Do now' })).toBeInTheDocument()
    expect(screen.getAllByText(/Why it matters:/).length).toBeGreaterThan(0)
    await userEvent.click(screen.getByRole('button', { name: 'Critical' }))
    expect(screen.queryByRole('region', { name: 'Within 30 days' })).not.toBeInTheDocument()
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })
})

describe('Plan to advisor', () => {
  it('opens the advisor with the question already asked, and hides the link when no scenario fits', async () => {
    resetMock()
    const { Plan } = await import('./Plan')
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(
      <QueryClientProvider client={qc}>
        <MemoryRouter initialEntries={['/plan']}>
          <Routes><Route path="/plan" element={<Plan />} /><Route path="/advisor" element={<Advisor />} /></Routes>
        </MemoryRouter>
      </QueryClientProvider>,
    )
    const cards = await screen.findAllByRole('listitem')
    const incident = cards.find(c => /incident/i.test(c.textContent ?? ''))
    if (incident) expect(within(incident).queryByRole('link', { name: /advisor/i })).not.toBeInTheDocument()
    const links = await screen.findAllByRole('link', { name: /Plan the fix with the advisor/ })
    await userEvent.click(links[0])
    expect(await screen.findByText(/Block legacy authentication and require MFA/)).toBeInTheDocument()
  })
})

describe('Onboarding', () => {
  it('explains each data source and the overall connection state', async () => {
    resetMock()
    const { Onboarding } = await import('./Onboarding')
    const { container } = wrap(<Onboarding />)
    expect(await screen.findByRole('heading', { name: /where our data comes from/i })).toBeInTheDocument()
    expect(await screen.findByText(/0 of 5 sources connected/)).toBeInTheDocument()
    expect(screen.getByText('Identity: who can sign in (Entra)')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Try a sample connection' }))
    expect(await screen.findByText('Everything is connected')).toBeInTheDocument()
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })
})
