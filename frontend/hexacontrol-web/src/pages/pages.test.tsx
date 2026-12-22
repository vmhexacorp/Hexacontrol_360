import { describe, expect, it, vi } from 'vitest'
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
import type { AdvisorResult, ChangeRequestView } from '../api/types'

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
    expect(within(screen.getByLabelText('Conversation')).getByText('Delete all mailboxes')).toBeInTheDocument()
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
    expect(await screen.findByText(/PA-02 ·/)).toBeInTheDocument()
  })

  it('shows every answer as one card: type, confidence, headline, what could not be checked, and the evidence', async () => {
    wrap(<Advisor />)
    await userEvent.click(await screen.findByRole('button', { name: /Protect data from AI/ }))
    const card = await screen.findByRole('article', { name: /change draft answer/i })
    expect(within(card).getByText('Change draft')).toBeInTheDocument()
    expect(within(card).getByText(/Likely: not yet checked against your live records/)).toBeInTheDocument()
    expect(within(card).getByText('What we could not check')).toBeInTheDocument()
    expect(within(card).getByText(/Nothing has been changed in your tenant\. An administrator must approve/)).toBeInTheDocument()
    // The change journey ends at approval and says nothing has changed.
    expect(within(card).getByRole('list', { name: /progress of this change/i })).toBeInTheDocument()
    expect(within(card).getByText(/Next: send this for approval/)).toBeInTheDocument()
    // Evidence is shown for the latest answer (right column) and inside the card for narrower screens.
    expect(screen.getAllByText(/Policy catalogue mock-dev/).length).toBeGreaterThan(0)
  })

  it('moves the change journey to "Waiting for approval" after sending for approval', async () => {
    resetMock()
    wrap(<Advisor />)
    await userEvent.click(await screen.findByRole('button', { name: /Protect data from AI/ }))
    await userEvent.click(await screen.findByRole('button', { name: 'Send for approval' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Submit request' }))
    expect(await screen.findByText('Waiting for approval.')).toBeInTheDocument()
  })

  it('Block example.com: asks devices, goal and strictness, then drafts with checks that are all unknown, and sends it for approval with the domain', async () => {
    resetMock()
    const { container } = wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Block example.com')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findByText('Which devices should the block of example.com cover?')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: /Pilot group/ }))
    expect(await screen.findByText('What do you want to achieve for example.com?')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Stop people opening it' }))
    expect(await screen.findByText('How strict should the block of example.com be to start with?')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Audit only' }))

    await screen.findByRole('table', { name: /Before anyone applies this/ })
    const cards = await screen.findAllByRole('article', { name: /change draft answer/i })
    const card = cards[cards.length - 1]
    expect(within(card).getAllByText(/Block access to example.com on company devices/).length).toBeGreaterThan(0)
    expect(within(card).getAllByText(/Draft pending SME validation/).length).toBeGreaterThan(0)
    const checks = within(card).getByRole('table', { name: /Before anyone applies this/ })
    const cells = within(checks).getAllByRole('row').slice(1)
    expect(cells).toHaveLength(7)
    cells.forEach(r => expect(within(r).getByText('Unknown')).toBeInTheDocument())          // never presented as checked
    expect(within(card).getByText(/None of the checks below were run/)).toBeInTheDocument()
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()

    await userEvent.click(within(card).getByRole('button', { name: 'Send for approval' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Submit request' }))
    expect((await screen.findAllByText(/Sent for approval as CR-0001|Waiting for approval/)).length).toBeGreaterThan(0)
    const sent = await mockRequest<ChangeRequestView[]>('GET', '/changes')
    expect(sent[0].request.package.target).toBe('example.com')
    expect(sent[0].request.package.name).toBe('Block example.com')
  })

  it('answers "Is my tenant ready to enforce this?" for the plan just shown, with unknowns shown as unknown', async () => {
    resetMock()
    const { container } = wrap(<Advisor />)
    await userEvent.click(await screen.findByRole('button', { name: /Protect data from AI/ }))
    await screen.findByRole('button', { name: 'Send for approval' })
    const box = screen.getByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Is my tenant ready to enforce this?')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    const needs = await screen.findByRole('table', { name: /What this plan needs/ })
    expect(within(needs).getAllByRole('row')).toHaveLength(4)
    expect(within(needs).getAllByText('Not validated yet').length).toBeGreaterThan(0)
    expect(within(needs).getByText('Unknown')).toBeInTheDocument()
    expect(screen.getByText(/have not been run yet/)).toBeInTheDocument()
    expect(screen.getByRole('table', { name: /Tenant readiness today/ })).toBeInTheDocument()
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })

  it('asks which plan when readiness is asked with no plan in view', async () => {
    resetMock()
    wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Is my tenant ready?')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findByText('Ready to enforce which plan?')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Secure admins' }))
    expect(await screen.findByRole('table', { name: /What this plan needs/ })).toBeInTheDocument()
    expect(screen.getByText(/No readiness percentage is given/)).toBeInTheDocument()
  })

  it('does not draft a block for a core Microsoft service, and sends an upload goal to data protection', async () => {
    resetMock()
    wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Block login.microsoftonline.com')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findByText(/it is a core Microsoft service/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Send for approval' })).not.toBeInTheDocument()
    await userEvent.type(box, 'Block sensitive files being uploaded to example.com')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findByText(/data-protection job \(Microsoft Purview\)/)).toBeInTheDocument()
  })

  it('does not guess about a tenant question: it says what it cannot check and offers no documentation answer', async () => {
    wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'How many users are in the tenant?')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    const card = await screen.findByRole('article', { name: /your tenant answer/i })
    expect(within(card).getByText(/I can't answer this from your tenant yet/)).toBeInTheDocument()
    expect(within(card).getByText('Cannot answer yet')).toBeInTheDocument()
    expect(within(card).queryByText('Documentation, not your tenant')).not.toBeInTheDocument()
    expect(within(card).getByText('What we could not check')).toBeInTheDocument()
  })

  it('fills the question box from the task list instead of sending, and remembers questions for this visit only', async () => {
    wrap(<Advisor />)
    await userEvent.click(await screen.findByRole('button', { name: /Draft a change/ }))
    const box = screen.getByLabelText(/describe what you want to protect/i)
    expect(box).toHaveValue('Require MFA for all administrators')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    await screen.findByRole('article')
    const rail = screen.getByRole('navigation', { name: /what would you like to do/i })
    expect(within(rail).getByRole('button', { name: 'Require MFA for all administrators' })).toBeInTheDocument()
    expect(window.localStorage.length + window.sessionStorage.length).toBe(0)
  })

  it('shows the sample-data note and the role', async () => {
    wrap(<Advisor />)
    expect(await screen.findByText(/The numbers in these answers are examples/)).toBeInTheDocument()
    expect(screen.getByText(/Role: /)).toBeInTheDocument()
  })

  it('picks a person with @ and shows a sign-in investigation: cause, timeline, evidence and next checks', async () => {
    const { container } = wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Why could @ale')
    const option = await screen.findByRole('option', { name: /Alex Example/ })
    await userEvent.click(option)
    expect(box).toHaveValue('Why could @Alex Example ')
    expect(screen.getByRole('button', { name: 'Remove Alex Example' })).toBeInTheDocument()   // chip
    await userEvent.type(box, 'not sign in to Teams yesterday?')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))

    const card = await screen.findByRole('article', { name: /investigation answer/i })
    expect(within(card).getByText(/Blocked: a compliant device is required\. 3 of 3 attempts failed for Teams/)).toBeInTheDocument()
    expect(within(card).getByText('Confirmed by a record')).toBeInTheDocument()
    const timeline = within(card).getByRole('region', { name: 'Sign-in attempts' })
    expect(within(timeline).getAllByRole('listitem')).toHaveLength(3)
    expect(within(timeline).getAllByText(/Error code 53000/).length).toBe(3)
    expect(within(timeline).getAllByText(/Require compliant device for Microsoft 365/).length).toBe(3)
    expect(within(card).getByText('Next safe checks (read-only)')).toBeInTheDocument()
    expect(within(card).getAllByText(/Sample data: these sign-ins are invented/).length).toBeGreaterThan(0)   // evidence limits
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })

  it('chooses from the picker with the keyboard and can remove the chip', async () => {
    wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Why could @pri')
    await screen.findByRole('option', { name: /Priya Example/ })
    await userEvent.keyboard('{Enter}')
    expect(box).toHaveValue('Why could @Priya Example ')
    await userEvent.click(screen.getByRole('button', { name: 'Remove Priya Example' }))
    expect(screen.queryByRole('button', { name: 'Remove Priya Example' })).not.toBeInTheDocument()
  })

  it('asks who and when instead of guessing, and keeps the app for a follow-up', async () => {
    wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Why could alex not sign in to Teams yesterday?')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findByText(/Which person is this about\? Type @ and choose them/)).toBeInTheDocument()

    await userEvent.type(box, 'Why could @ale')
    await userEvent.click(await screen.findByRole('option', { name: /Alex Example/ }))
    await userEvent.type(box, 'not sign in to Teams?')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findByText('Which time period should I look at?')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Yesterday' }))      // a choice button, same investigation
    expect(await screen.findByText(/3 of 3 attempts failed for Teams/)).toBeInTheDocument()
    await userEvent.type(box, 'and last week?')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findAllByText(/3 of 3 attempts failed for Teams/)).toHaveLength(2)
    expect(screen.getAllByText(/the last 7 days/).length).toBeGreaterThan(0)
  })

  it('says plainly when nobody has any sign-ins in the period', async () => {
    wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Why could @pri')
    await userEvent.click(await screen.findByRole('option', { name: /Priya Example/ }))
    await userEvent.type(box, 'not sign in to Teams yesterday?')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findByText(/No sign-in attempts were found for Teams/)).toBeInTheDocument()
    expect(screen.getByText(/Nothing here shows why the person could not sign in/)).toBeInTheDocument()
  })

  it('looks up licences for a group: counts, exceptions first, parts turned off, and a CSV download', async () => {
    const { container } = wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Which licences are assigned to @fin')
    await userEvent.click(await screen.findByRole('option', { name: /Finance Example/ }))
    await userEvent.type(box, 'now?')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))

    const card = await screen.findByRole('article', { name: /your tenant answer/i })
    expect(within(card).getByText('7 of 8 people in this group have a licence. 2 need a look.')).toBeInTheDocument()
    expect(within(card).getByText('Confirmed by a record')).toBeInTheDocument()
    const bySku = within(card).getByRole('table', { name: /Licences in use/ })
    expect(within(bySku).getByText('Microsoft 365 E5 (SPE_E5)')).toBeInTheDocument()
    expect(within(card).getByRole('table', { name: /turned off/ })).toBeInTheDocument()
    const people = within(card).getByRole('table', { name: /People \(exceptions first\)/ })
    expect(within(people).getByText(/Showing 8 of 8/)).toBeInTheDocument()
    expect(within(people).getAllByRole('columnheader')).toHaveLength(6)
    const first = within(people).getAllByRole('row')[1]
    expect(within(first).getByText('Finance Leaver Example')).toBeInTheDocument()            // an exception, so it is listed first
    expect(within(first).getByText(/disabled but still holds a licence/)).toBeInTheDocument()
    expect(within(card).getByText(/No rule was given for a required licence/)).toBeInTheDocument()

    let saved: Blob | null = null
    const create = vi.fn((b: Blob) => { saved = b; return 'blob:x' })
    Object.assign(URL, { createObjectURL: create, revokeObjectURL: vi.fn() })
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
    await userEvent.click(within(card).getByRole('button', { name: 'Download CSV' }))
    await vi.waitFor(() => expect(create).toHaveBeenCalled())
    const text = await new Promise<string>(res => { const fr = new FileReader(); fr.onload = () => res(String(fr.result)); fr.readAsText(saved!) })
    expect(text).toContain('Name,Sign-in name,Account,Licences,Turned-off parts,Note')
    expect(text.split('\r\n').filter(Boolean)).toHaveLength(9)
    click.mockRestore()
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })

  it('builds the Windows compliance report: totals add up, other states listed, filters, CSV matches the filter', async () => {
    const { container } = wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Generate Windows Intune compliance report')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))

    const card = await screen.findByRole('article', { name: /report answer/i })
    expect(within(card).getByText('12 Windows devices: 8 compliant, 2 not compliant, 2 in other states. 2 have not synced in over 30 days.')).toBeInTheDocument()
    expect(within(card).getByText('No sync for 30+ days')).toBeInTheDocument()
    const states = within(card).getByRole('table', { name: /Other states/ })
    expect(within(states).getByText('inGracePeriod')).toBeInTheDocument()
    const devices = within(card).getByRole('table', { name: /^Devices/ })
    expect(within(devices).getByText(/Showing 12 of 12/)).toBeInTheDocument()
    expect(within(within(devices).getAllByRole('row')[1]).getByText('LAPTOP-EXAMPLE-09')).toBeInTheDocument()   // not compliant first
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()

    await userEvent.click(within(card).getByRole('button', { name: 'Show only non-compliant devices' }))
    const cards = await screen.findAllByRole('article', { name: /report answer/i })
    const filtered = cards[cards.length - 1]
    expect(await within(filtered).findByText(/Showing only the 2 not compliant devices of 12/)).toBeInTheDocument()
    expect(within(filtered).getByText('12')).toBeInTheDocument()                                             // totals unchanged

    let saved: Blob | null = null
    Object.assign(URL, { createObjectURL: vi.fn((b: Blob) => { saved = b; return 'blob:x' }), revokeObjectURL: vi.fn() })
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
    await userEvent.click(within(filtered).getByRole('button', { name: 'Download CSV' }))
    await vi.waitFor(() => expect(saved).not.toBeNull())
    const text = await new Promise<string>(res => { const fr = new FileReader(); fr.onload = () => res(String(fr.result)); fr.readAsText(saved!) })
    expect(text).toContain('Device,Primary user,Compliance,OS version,Last sync (UTC),Days since sync')
    expect(text.split('\r\n').filter(Boolean)).toHaveLength(3)
    expect(click.mock.contexts[0] && (click.mock.contexts[0] as HTMLAnchorElement).download).toMatch(/^windows-compliance-\d{8}\.csv$/)
    click.mockRestore()
  })

  it('limits the report to the devices of a picked group', async () => {
    wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Windows compliance report for @fin')
    await userEvent.click(await screen.findByRole('option', { name: /Finance Example/ }))
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    const card = await screen.findByRole('article', { name: /report answer/i })
    expect(within(card).getByText('5 Windows devices: 3 compliant, 1 not compliant, 1 in other states. 1 has not synced in over 30 days.')).toBeInTheDocument()
    expect(within(card).getByText(/matched to the group through their primary user/)).toBeInTheDocument()
  })

  it('does not assume the required licence: asks which, then answers the rule it was given', async () => {
    wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Which licences are missing in @fin')
    await userEvent.click(await screen.findByRole('option', { name: /Finance Example/ }))
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    expect(await screen.findByText('Which licence should everyone in this group have?')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Microsoft 365 E5 (SPE_E5)' }))
    expect(await screen.findByText('Licensed but not E5')).toBeInTheDocument()
    expect(screen.getAllByText(/Has a licence but not E5/).length).toBe(2)
  })

  it('shows the first 50 rows of a long list with the total, and loads 50 more on request', async () => {
    wrap(<Advisor />)
    const box = await screen.findByLabelText(/describe what you want to protect/i)
    await userEvent.type(box, 'Which licences are assigned to @large')
    await userEvent.click(await screen.findByRole('option', { name: /Large Example/ }))
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    const table = await screen.findByRole('table', { name: /People \(exceptions first\)/ })
    expect(within(table).getByText(/Showing 50 of 120/)).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Show next 50' }))
    expect(await screen.findByText(/Showing 100 of 120/)).toBeInTheDocument()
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
    expect(await within(await screen.findByLabelText('Conversation')).findByText(/Block legacy authentication and require MFA/)).toBeInTheDocument()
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
