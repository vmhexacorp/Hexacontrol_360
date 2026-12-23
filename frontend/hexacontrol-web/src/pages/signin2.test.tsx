import { beforeEach, describe, expect, it, vi } from 'vitest'
import { fireEvent, render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { axe } from 'vitest-axe'
import { InvestigateSignIn } from './InvestigateSignIn'
import { AnswerCard } from '../components/advisor/AnswerCard'
import { DiagnosisPanel, isMicrosoftLink } from '../components/signin/DiagnosisPanel'
import { resetMock, mockDownloadPost, mockRequest } from '../api/mock'
import type { ChatResponse, SignInDiagnosis, SignInStatus } from '../api/types'

// ENG-002 Phase 2 screen: question bar, diagnosis, export, chat hand-off. Invented people at example.com (mock layer).

const status: SignInStatus = { enabled: true, roleAllowed: true, defaultHalfWindowMinutes: 30, maxWindowDays: 7, maxEvents: 200, retentionDays: 30, apps: ['teams'] }

function wrap(ui: React.ReactNode, entry: string | { pathname: string; state?: unknown } = '/investigate/signin') {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  qc.setQueryData(['signin-status'], status)
  return render(<QueryClientProvider client={qc}><MemoryRouter initialEntries={[entry]}>{ui}</MemoryRouter></QueryClientProvider>)
}

async function searchAlex() {
  await userEvent.type(await screen.findByLabelText('Person'), 'alex')
  await userEvent.click(screen.getByRole('button', { name: 'Find person' }))
  await userEvent.click(await screen.findByRole('button', { name: /^Alex Example/ }))
  await userEvent.click(screen.getByRole('button', { name: 'Search' }))
  return screen.findByRole('list', { name: /Sign-in timeline/ })
}

beforeEach(() => resetMock())

describe('Sign-in diagnosis and export', () => {
  it('analyses a failed sign-in: names the failed policy, says how sure it is, keeps report-only apart, and passes axe', async () => {
    const { container } = wrap(<InvestigateSignIn />)
    const timeline = await searchAlex()
    await userEvent.click(within(timeline).getByRole('button', { name: /Failed/ }))
    await userEvent.click(screen.getByRole('button', { name: 'Analyse this sign-in' }))

    const panel = await screen.findByRole('region', { name: 'What happened' })
    expect(panel).toHaveAttribute('aria-live', 'polite')
    expect(within(panel).getByText(/Confirmed/)).toBeInTheDocument()                  // a word, not only a colour
    expect(panel).toHaveTextContent('The policy that failed was "Require compliant device (example)"')
    expect(panel).toHaveTextContent('Report-only results are listed apart and do not explain it')
    const checks = within(panel).getAllByRole('listitem').filter(li => li.closest('ol'))
    expect(checks.length).toBeLessThanOrEqual(3)
    expect(within(panel).getByRole('link', { name: /Check device compliance in Intune/ })).toHaveAttribute('href', 'https://intune.microsoft.com/')
    expect(panel).toHaveTextContent('You will know it worked when')
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })

  it('does not call an MFA prompt a failed sign-in and states the later success', async () => {
    wrap(<InvestigateSignIn />)
    const timeline = await searchAlex()
    await userEvent.click(within(timeline).getByRole('button', { name: /Interrupted/ }))
    await userEvent.click(screen.getByRole('button', { name: 'Analyse this sign-in' }))
    const panel = await screen.findByRole('region', { name: 'What happened' })
    expect(panel).toHaveTextContent('This is a prompt, not a failed sign-in')
    expect(panel).toHaveTextContent('does not show that the person failed MFA')
    expect(panel).toHaveTextContent('A later sign-in to Microsoft Teams')
  })

  it('analyses all sign-ins and marks it multi-event; with no policy detail it names no policy', async () => {
    wrap(<InvestigateSignIn />)
    await userEvent.type(await screen.findByLabelText('Person'), 'casey')
    await userEvent.click(screen.getByRole('button', { name: 'Find person' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Search' }))
    await userEvent.click(await screen.findByRole('button', { name: /Analyse all 1/ }))
    expect(await screen.findByRole('region', { name: 'What happened' })).toHaveTextContent('so no policy is named')

    await userEvent.click(screen.getByRole('button', { name: 'Search' }))   // new search clears the old answer
    expect(screen.queryByRole('region', { name: 'What happened' })).not.toBeInTheDocument()
  })

  it('says no events never means no issue', async () => {
    wrap(<InvestigateSignIn />)
    await userEvent.type(await screen.findByLabelText('Person'), 'sam')
    await userEvent.click(screen.getByRole('button', { name: 'Find person' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Search' }))
    await screen.findByText(/^Searching: Sam Example/)
    expect(screen.getByRole('button', { name: /Analyse all 0/ })).toBeDisabled()
  })

  it('exports with IP and location left out unless the box is ticked', async () => {
    const created: Blob[] = []
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: (b: Blob) => { created.push(b); return 'blob:x' }, revokeObjectURL: () => {} }))
    wrap(<InvestigateSignIn />)
    await searchAlex()
    expect(screen.getByLabelText('Include IP address and location')).not.toBeChecked()
    await userEvent.click(screen.getByRole('button', { name: 'JSON' }))
    expect(await screen.findByText(/IP address and location left out/)).toBeInTheDocument()
    expect(await created[0].text()).not.toContain('203.0.113.9')

    await userEvent.click(screen.getByLabelText('Include IP address and location'))
    await userEvent.click(screen.getByRole('button', { name: 'CSV' }))
    expect(await screen.findByText(/with IP address and location/)).toBeInTheDocument()
    expect(await created[1].text()).toContain('203.0.113.9')
    vi.unstubAllGlobals()
  })

  it('the mock export mirrors the server: no diagnosis says so, IP is left out, and the print view has no raw markup', async () => {
    const c = await mockRequest<{ caseId: string }>('POST', '/investigations/signin/search', { subjectUserId: 'a1e4c000-0000-4000-8000-000000000001', date: '2026-12-21' })
    const path = `/investigations/signin/${c.caseId}/export`
    const html = await mockDownloadPost(path, { format: 'print' }).blob.text()
    expect(html).not.toContain('<script')
    expect(html).toContain('No diagnosis was run')
    expect(html).not.toContain('203.0.113.9')
    expect(await mockDownloadPost(path, { format: 'csv' }).blob.text()).not.toContain('203.0.113.9')
    expect(() => mockDownloadPost(path, { format: 'pdf' })).toThrow()
    expect(() => mockDownloadPost('/investigations/signin/ffffffffffffffffffffffff/export', { format: 'json' })).toThrow()
  })

  it('only makes static microsoft.com https links clickable', () => {
    expect(isMicrosoftLink('https://entra.microsoft.com/')).toBe(true)
    for (const bad of ['http://entra.microsoft.com/', 'https://evilmicrosoft.com/', 'https://microsoft.com.evil.example/', 'javascript:alert(1)', 'https://u:p@entra.microsoft.com/', '', null, undefined])
      expect(isMicrosoftLink(bad as string | null | undefined)).toBe(false)
    const d: SignInDiagnosis = { caseId: 'c', multiEvent: false, certainty: 'UNKNOWN', headline: '<img src=x onerror=alert(1)>', findings: [], limitations: [], playbookStatus: 'x', analysedIds: [],
      recommendedChecks: [{ text: 'Bad link', portalUrl: 'javascript:alert(1)', validate: 'v' }] }
    const { container } = render(<DiagnosisPanel d={d} />)
    expect(container.querySelector('img')).toBeNull()
    expect(container.querySelector('a')).toBeNull()
    expect(screen.getByText('<img src=x onerror=alert(1)>')).toBeInTheDocument()
  })
})

describe('Question bar and chat hand-off', () => {
  it('reads a question into the fields, finds the person, and searches nothing until Search is pressed', async () => {
    wrap(<InvestigateSignIn />)
    await userEvent.type(await screen.findByLabelText('Ask in your own words'), 'Why was Alex Example blocked from Teams yesterday around 10:30?')
    await userEvent.click(screen.getByRole('button', { name: 'Read it' }))
    expect(await screen.findByText(/Check it, then press Search/)).toBeInTheDocument()
    expect(await screen.findByText(/Chosen:/)).toHaveTextContent('Alex Example')
    expect(screen.getByLabelText('Time (optional)')).toHaveValue('10:30')
    expect(screen.getByLabelText('App')).toHaveValue('teams')
    expect(screen.queryByRole('list', { name: /Sign-in timeline/ })).not.toBeInTheDocument()
  })

  it('asks for what is missing', async () => {
    wrap(<InvestigateSignIn />)
    await userEvent.type(await screen.findByLabelText('Ask in your own words'), 'Why can I not get in?')
    await userEvent.click(screen.getByRole('button', { name: 'Read it' }))
    expect(await screen.findByText(/I still need: person and date/)).toBeInTheDocument()
  })

  it('opens from the chat with the question carried in router state, not in the address', async () => {
    const resp = { source: 'deterministic', intent: 'answer', message: '', result: null, clarifyingQuestion: null, notice: null, supportedScenarios: null, catalogueVersion: 'x',
      answer: { requestType: 'INVESTIGATION', status: 'answered', headline: 'Sign-in questions are answered on the investigation screen.', confidence: 'unknown', evidence: [], blocks: [], unknowns: [],
        nextActions: [{ label: 'Open the sign-in investigation screen', kind: 'open-signin', value: '' }], context: {} } } as ChatResponse
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    qc.setQueryData(['signin-status'], status)
    render(<QueryClientProvider client={qc}><MemoryRouter initialEntries={['/advisor']}><Routes>
      <Route path="/advisor" element={<AnswerCard response={resp} request={{ prompt: 'Why was Alex Example blocked from Teams yesterday?', scope: 'all', mode: 'recommend' }} onAsk={() => {}} busy={false} />} />
      <Route path="/investigate/signin" element={<InvestigateSignIn />} />
    </Routes></MemoryRouter></QueryClientProvider>)
    const link = screen.getByRole('link', { name: 'Open the sign-in investigation screen' })
    expect(link.getAttribute('href')).toBe('/investigate/signin')                      // no question text in the URL
    await userEvent.click(link)
    expect(await screen.findByLabelText('Ask in your own words')).toHaveValue('Why was Alex Example blocked from Teams yesterday?')
    fireEvent.click(screen.getByRole('button', { name: 'Read it' }))
    expect(await screen.findByText(/Check it, then press Search/)).toBeInTheDocument()
  })
})
