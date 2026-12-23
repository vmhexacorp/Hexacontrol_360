import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter } from 'react-router-dom'
import { Posture } from './Posture'
import { Report } from './Report'
import { Advisor } from './Advisor'
import { api } from '../api/client'
import { mockRequest } from '../api/mock'
import type { Posture as PostureDto, ScenarioCatalogue, WorkloadPosture } from '../api/types'

const wl = (workload: WorkloadPosture['workload'], score: number, improvements: number, facts: string[]): WorkloadPosture =>
  ({ workload, label: workload[0].toUpperCase() + workload.slice(1), score, improvements, color: '#1267b3', facts })

// What a live tenant returns today: Entra and Intune are real, Purview is live but unscored (seeded 54 still sent), Azure is not connected.
const livePosture: PostureDto = {
  overallScore: 70, prioritizedGaps: 41,
  workloads: [
    wl('entra', 68, 3, ['68% MFA registration']),
    wl('intune', 83, 2, ['487 devices enrolled']),
    wl('purview', 54, 5, ['4 sensitivity labels available']),
    wl('azure', 76, 9, ['Defender for Cloud enabled on 2 subscriptions', 'Sample data: no live data for this workload (see Connectors page)']),
  ],
  priorities: [],
}

function serve(overrides: Record<string, unknown>) {
  vi.spyOn(api, 'get').mockImplementation(((path: string) =>
    path in overrides ? Promise.resolve(overrides[path]) : mockRequest('GET', path)) as typeof api.get)
}

function wrap(ui: React.ReactNode) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={qc}><MemoryRouter>{ui}</MemoryRouter></QueryClientProvider>)
}

afterEach(() => vi.restoreAllMocks())

describe('Live tenant: example data is never shown as real', () => {
  it('Posture: an unconnected area shows no score, Purview shows no seeded score, and the gap total leaves out example areas', async () => {
    serve({ '/posture': livePosture })
    wrap(<Posture />)
    const azure = await screen.findByRole('button', { name: /Cloud infrastructure/ })
    expect(azure.textContent).toContain('Example data')
    expect(azure.textContent).not.toContain('76')
    expect(azure.textContent).not.toMatch(/9 improvements/)
    const purview = screen.getByRole('button', { name: /Sensitive data protection/ })
    expect(purview.textContent).toContain('Live, not scored')
    expect(purview.textContent).not.toContain('54')
    expect(screen.getByRole('button', { name: /Who can get in/ }).textContent).toContain('68%')
    // 3 + 2 + 5 (Entra, Intune, Purview). The server's 41 would include Azure's seeded 9.
    expect(screen.getByText('Prioritized gaps').parentElement?.textContent).toBe('10Prioritized gaps')

    await userEvent.click(azure)
    const panel = await screen.findByRole('region', { name: /what we found/i })
    expect(panel.textContent).toContain('Example data: this area is not connected yet')
    expect(panel.textContent).not.toMatch(/76%/)
  })

  it('Report: the scorecard leaves out example and unscored areas', async () => {
    serve({ '/posture': livePosture })
    wrap(<Report />)
    await screen.findByText(/Posture scorecard/)
    const row = (name: string) => screen.getAllByRole('row').find(r => within(r).queryByText(name))!
    expect(row('Azure').textContent).toContain('Example data')
    expect(row('Azure').textContent).not.toContain('76')
    expect(row('Purview').textContent).toContain('Not scored')
    expect(row('Purview').textContent).not.toContain('54')
    expect(row('Entra').textContent).toContain('68%')
    // Average of Entra 68 and Intune 83 only, and it says so.
    expect(screen.getByText(/Average of the 2 areas with a real score/).parentElement?.textContent).toMatch(/^76/)
  })

  const catalogue = async (scopes: ScenarioCatalogue['scopes']) => ({ ...(await mockRequest<ScenarioCatalogue>('GET', '/scenarios')), scopes })

  it('Advisor: only groups that were really counted are offered', async () => {
    serve({
      '/tenant': { tenantName: 'Contoso', syntheticData: false },
      '/scenarios': await catalogue([
        { id: 'finance', label: 'Finance users · 126 (sample: set Graph:ScopeGroups:finance)', users: 126 },
        { id: 'pilot', label: 'Pilot group · 25 (sample: set Graph:ScopeGroups:pilot)', users: 25 },
        { id: 'all', label: 'All enabled members · 236 (live)', users: 236 },
      ]),
    })
    wrap(<Advisor />)
    const select = await screen.findByLabelText('Which people does this cover?')
    expect(within(select).getAllByRole('option').map(o => o.textContent)).toEqual(['All enabled members · 236 (live)'])
    expect(select).toHaveValue('all')
  })

  it('Advisor: when no group could be counted, every entry is marked as an example', async () => {
    serve({
      '/tenant': { tenantName: 'Contoso', syntheticData: false },
      '/scenarios': await catalogue([
        { id: 'finance', label: 'Finance users · 126', users: 126 },
        { id: 'all', label: 'All employees · 2,450', users: 2450 },
      ]),
    })
    wrap(<Advisor />)
    const select = await screen.findByLabelText('Which people does this cover?')
    expect(within(select).getAllByRole('option').map(o => o.textContent)).toEqual([
      'Finance users · 126 (example numbers)', 'All employees · 2,450 (example numbers)',
    ])
  })

  it('Advisor: in demo mode the example groups stay available', async () => {
    serve({ '/tenant': { tenantName: 'Demo', syntheticData: true } })
    wrap(<Advisor />)
    const select = await screen.findByLabelText('Which people does this cover?')
    expect(within(select).getAllByRole('option').length).toBe(3)
  })

  it('Advisor opens at the top: no auto-scroll and no inner scroll box before the first question', async () => {
    const spy = vi.fn()
    Element.prototype.scrollIntoView = spy
    serve({ '/tenant': { tenantName: 'Demo', syntheticData: true } })
    wrap(<Advisor />)
    await screen.findByRole('heading', { name: /How can I help secure/ })
    expect(spy).not.toHaveBeenCalled()
    expect(screen.getByLabelText('Conversation').querySelector('.ad-thread')).toHaveClass('empty')
    await userEvent.type(screen.getByLabelText(/describe what you want to protect/i), 'Delete all mailboxes{Enter}')
    await screen.findByText(/Outside the supported catalogue/)
    expect(spy).toHaveBeenCalled()
    expect(screen.getByLabelText('Conversation').querySelector('.ad-thread')).not.toHaveClass('empty')
  })
})
