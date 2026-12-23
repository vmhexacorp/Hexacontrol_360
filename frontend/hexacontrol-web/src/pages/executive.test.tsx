import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom'
import { axe } from 'vitest-axe'
import { Executive } from './Executive'
import { api } from '../api/client'
import { mockRequest } from '../api/mock'
import type { Finding, FindingStatus, Workload } from '../api/types'

const f = (workload: Workload, n: number, status: FindingStatus, extra: Partial<Finding> = {}): Finding => ({
  findingId: `${workload}-${n}`, controlId: `${workload.toUpperCase()}-T-${n}`, currentState: `${workload} fact ${n}`, status, ...extra,
})

/** Serves the mock API, except for the paths given. An Error value makes that request fail; 'never' keeps it pending. */
function serve(overrides: Record<string, Finding[] | Error | 'never'> = {}) {
  vi.spyOn(api, 'get').mockImplementation(((path: string) => {
    const o = overrides[path]
    if (o === 'never') return new Promise(() => {})
    if (o instanceof Error) return Promise.reject(o)
    if (o) return Promise.resolve(o)
    return mockRequest('GET', path)
  }) as typeof api.get)
}

function Where() {
  const l = useLocation()
  return <div data-testid="where">{l.pathname}|{JSON.stringify(l.state)}</div>
}

function renderPage() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={qc}>
      <MemoryRouter>
        <Routes>
          <Route path="/" element={<Executive />} />
          <Route path="*" element={<Where />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  )
}

afterEach(() => vi.restoreAllMocks())

describe('Executive overview', () => {
  it('counts come from the findings: 1 critical, 2 high, 3 of 5 assessed', async () => {
    serve()
    renderPage()
    expect(await screen.findByText(/3 of 5 workloads assessed/)).toBeInTheDocument()
    const banner = screen.getByRole('region', { name: 'Risk summary' })
    expect(banner.textContent).toMatch(/1 critical risk(?!s)/)
    expect(banner.textContent).toMatch(/2 high risks/)
    expect(banner.textContent).toMatch(/Findings from Entra, Defender and Intune/)
    expect(within(banner).getByText('3 of 5')).toBeInTheDocument()

    const rows = within(screen.getByRole('region', { name: 'Top business risks' })).getAllByRole('listitem')
    expect(rows).toHaveLength(3)
    expect(rows[0].textContent).toMatch(/Critical.*Privileged account protection.*Identity team/)
    expect(rows[1].textContent).toMatch(/High.*Open Defender incidents.*Security Operations/)
    expect(rows[2].textContent).toMatch(/High.*Device noncompliance.*Endpoint team/)
  })

  it('follows the data, not the design: other counts, more than three risks, a missing impact', async () => {
    serve({
      '/posture/entra': [f('entra', 1, 'Critical'), f('entra', 2, 'Critical', { businessImpact: 'Admins exposed' }), f('entra', 3, 'Attention'), f('entra', 4, 'Attention')],
      '/posture/defender': [f('defender', 1, 'Healthy')],
      '/posture/intune': [f('intune', 1, 'Info')],
    })
    renderPage()
    expect(await screen.findByText(/2 of 5 workloads assessed/)).toBeInTheDocument()
    const banner = screen.getByRole('region', { name: 'Risk summary' })
    expect(banner.textContent).toMatch(/2 critical risks/)
    expect(banner.textContent).toMatch(/2 high risks/)
    expect(banner.textContent).toMatch(/Findings from Entra and Defender/)
    const risks = screen.getByRole('region', { name: 'Top business risks' })
    expect(within(risks).getAllByRole('listitem')).toHaveLength(3)
    expect(within(risks).getByRole('link', { name: 'View all 4' })).toHaveAttribute('href', '/posture')
    expect(risks.textContent).toMatch(/Not yet described/)
    expect(risks.textContent).toMatch(/Admins exposed/)
  })

  it('never counts Sample findings, and unassessed or unscored cards show no number', async () => {
    serve({
      '/posture/entra': [f('entra', 1, 'Sample'), f('entra', 2, 'Sample')],
      '/posture/defender': [f('defender', 1, 'Unavailable')],
      '/posture/intune': [f('intune', 1, 'Healthy')],
      '/posture/purview': [f('purview', 1, 'Healthy'), f('purview', 5, 'Sample')],
      '/posture/azure': [f('azure', 1, 'Sample')],
    })
    renderPage()
    expect(await screen.findByText(/2 of 5 workloads assessed/)).toBeInTheDocument()
    expect(screen.getByRole('region', { name: 'Risk summary' }).textContent).toMatch(/0 critical risks/)
    expect(screen.getByText(/No critical or high findings in Intune and Purview/, { selector: 'p' })).toBeInTheDocument()

    const entra = screen.getByRole('button', { name: /^Entra/ })
    expect(entra.textContent).toContain('Not assessed')
    expect(entra.textContent).not.toMatch(/\d/)
    expect(screen.getByRole('button', { name: /^Defender/ }).textContent).not.toMatch(/\d/)
    expect(screen.getByRole('button', { name: /^Azure/ }).textContent).not.toMatch(/\d/)
    const purview = screen.getByRole('button', { name: /^Purview/ })
    expect(purview.textContent).toContain('Live, not scored')
    expect(purview.textContent).not.toMatch(/54/)
    expect(screen.getByRole('button', { name: /^Intune/ }).textContent).toMatch(/\d+%.*compliant devices/)

    // The detail panel must not print Purview's seeded number either.
    await userEvent.click(purview)
    const panel = await screen.findByRole('region', { name: /what we found/i })
    expect(panel.textContent).toContain('Live, not scored')
    expect(panel.textContent).not.toMatch(/54%/)
  })

  it('explains each score in plain words, using the finding\'s own numbers and never the Sample ones', async () => {
    serve({
      '/posture/entra': [f('entra', 1, 'Attention', { currentState: '68% MFA registration across 260 users' })],
      '/posture/defender': [f('defender', 2, 'Sample', { currentState: 'Secure Score 11 of 99' }), f('defender', 1, 'Healthy')],
      '/posture/intune': [f('intune', 1, 'Healthy', { currentState: '487 devices enrolled; 18 currently non-compliant' })],
      '/posture/purview': [f('purview', 1, 'Healthy')],
      '/posture/azure': [f('azure', 1, 'Sample')],
    })
    renderPage()
    expect(await screen.findByText(/4 of 5 workloads assessed/)).toBeInTheDocument()
    const entra = screen.getByRole('button', { name: /^Entra/ })
    expect(entra.textContent).toMatch(/registered for multi-factor sign-in/)
    expect(entra.textContent).toMatch(/From your data: 68% MFA registration across 260 users/)
    expect(screen.getByRole('button', { name: /^Intune/ }).textContent).toMatch(/From your data: 487 devices enrolled; 18 currently non-compliant/)
    const defender = screen.getByRole('button', { name: /^Defender/ })
    expect(defender.textContent).toMatch(/Secure Score: points earned/)
    expect(defender.textContent).not.toMatch(/From your data/)
    expect(screen.getByRole('button', { name: /^Purview/ }).textContent).toMatch(/No score is given/)
    expect(screen.getByRole('button', { name: /^Azure/ }).textContent).toMatch(/No live data yet, so no score is shown/)
  })

  it('says "No live assessment yet" with a link, and no counts, when nothing is assessed', async () => {
    serve({
      '/posture/entra': [f('entra', 1, 'Sample')], '/posture/defender': [f('defender', 1, 'Sample')],
      '/posture/intune': [f('intune', 1, 'Sample')], '/posture/purview': [f('purview', 1, 'Sample')], '/posture/azure': [f('azure', 1, 'Sample')],
    })
    renderPage()
    expect((await screen.findAllByText('No live assessment yet')).length).toBeGreaterThan(0)
    expect(screen.getAllByRole('link', { name: 'Check connections' })[0]).toHaveAttribute('href', '/onboarding')
    expect(screen.queryByText(/critical risk/)).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Review/ })).not.toBeInTheDocument()
  })

  it('shows no zero while loading', async () => {
    serve({ '/posture/entra': 'never' })
    renderPage()
    expect(await screen.findByText(/Checking your workloads/)).toBeInTheDocument()
    expect(screen.queryByText(/0 critical/)).not.toBeInTheDocument()
    expect(screen.queryByText(/0 of 5/)).not.toBeInTheDocument()
    expect(screen.getByText(/checking workloads/)).toBeInTheDocument()
    // The other cards still render as their data arrives.
    expect((await screen.findByRole('button', { name: /^Defender/ })).textContent).toMatch(/\d+%/)
    expect(screen.getByRole('button', { name: /^Entra/ }).textContent).toContain('Loading')
  })

  it('a failed workload says so, counts are partial, and Retry reloads it', async () => {
    serve({ '/posture/entra': new Error('boom') })
    renderPage()
    expect(await screen.findByText(/Partial: could not load Entra/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /^Entra/ }).textContent).toContain('Could not load')
    expect(screen.getByText(/2 of 5 workloads assessed \(partial\)/)).toBeInTheDocument()
    vi.restoreAllMocks()
    serve()
    await userEvent.click(screen.getByRole('button', { name: 'Retry' }))
    expect(await screen.findByText(/3 of 5 workloads assessed$/)).toBeInTheDocument()
  })

  it('Ask: advisor questions go to the advisor in router state, priority questions to the plan, empty does nothing', async () => {
    serve()
    renderPage()
    const box = await screen.findByLabelText('Your question')
    await userEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect(screen.queryByTestId('where')).not.toBeInTheDocument()

    await userEvent.type(box, 'Why was a user blocked from Teams?{Enter}')
    const where = await screen.findByTestId('where')
    expect(where.textContent).toBe('/advisor|' + JSON.stringify({ request: { prompt: 'Why was a user blocked from Teams?' }, autorun: true }))
  })

  it('Ask: "what should we fix first" opens the plan', async () => {
    serve()
    renderPage()
    await userEvent.type(await screen.findByLabelText('Your question'), 'What should we fix first this month?')
    await userEvent.click(screen.getByRole('button', { name: 'Ask' }))
    expect((await screen.findByTestId('where')).textContent).toMatch(/^\/plan\|/)
  })

  it('Review critical risk opens that workload and puts focus on the finding', async () => {
    serve()
    renderPage()
    await userEvent.click(await screen.findByRole('button', { name: /Review critical risk/ }))
    const panel = await screen.findByRole('region', { name: /what we found/i })
    expect(panel.textContent).toMatch(/Entra/i)
    const head = within(panel).getByRole('button', { name: /96% MFA registration/ })
    expect(head).toHaveAttribute('aria-expanded', 'true')
    await waitFor(() => expect(head).toHaveFocus())
  })

  it('offers "Review top risk" when only high risks exist, and no button when there are none', async () => {
    serve({ '/posture/entra': [f('entra', 1, 'Attention')], '/posture/defender': [f('defender', 1, 'Healthy')], '/posture/intune': [f('intune', 1, 'Healthy')] })
    const first = renderPage()
    expect(await screen.findByRole('button', { name: /Review top risk/ })).toBeInTheDocument()
    first.unmount()
    vi.restoreAllMocks()
    serve({ '/posture/entra': [f('entra', 1, 'Healthy')], '/posture/defender': [f('defender', 1, 'Healthy')], '/posture/intune': [f('intune', 1, 'Healthy')] })
    renderPage()
    await screen.findByText(/3 of 5 workloads assessed/)
    expect(screen.queryByRole('button', { name: /Review/ })).not.toBeInTheDocument()
  })

  it('next steps come from the plan, and the links go to the plan and approvals', async () => {
    serve()
    renderPage()
    const steps = await screen.findByRole('region', { name: 'Recommended next steps' })
    await waitFor(() => expect(within(steps).getByText('Disable legacy authentication')).toBeInTheDocument())
    expect(within(steps).getByText('Finance AI data protection pilot')).toBeInTheDocument()
    expect(within(steps).getByRole('link', { name: 'View improvement plan' })).toHaveAttribute('href', '/plan')
    expect(within(steps).getByRole('link', { name: 'View approvals' })).toHaveAttribute('href', '/approval')
    expect(within(steps).getByText('Approvals do not deploy changes.')).toBeInTheDocument()
  })

  it('has no accessibility violations, with and without the detail panel', async () => {
    serve()
    const { container } = renderPage()
    await screen.findByText(/3 of 5 workloads assessed/)
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
    await userEvent.click(screen.getByRole('button', { name: /^Intune/ }))
    await screen.findByRole('region', { name: /what we found/i })
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })
})
