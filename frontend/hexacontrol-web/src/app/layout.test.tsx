import { beforeEach, describe, expect, it } from 'vitest'
import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { axe } from 'vitest-axe'
import { Layout } from './Layout'
import { routes } from './routes'

function renderAt(path: string) {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={qc}>
      <MemoryRouter initialEntries={[path]}>
        <Routes><Route element={<Layout />}><Route path="*" element={<h1>Page</h1>} /></Route></Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  )
}

beforeEach(() => localStorage.clear())

describe('Layout menu', () => {
  it('lists every page by name, marks the current one, and has no accessibility violations', async () => {
    const { container } = renderAt('/plan')
    const nav = screen.getByRole('navigation', { name: 'Primary' })
    for (const r of routes) expect(within(nav).getByRole('link', { name: r.label })).toHaveAttribute('href', r.path)
    expect(within(nav).getByRole('link', { name: 'Improvement Plan' })).toHaveAttribute('aria-current', 'page')
    expect(await axe(container, { rules: { 'color-contrast': { enabled: false } } })).toHaveNoViolations()
  })

  it('collapses to icons, keeps every link name, and remembers the choice', async () => {
    const first = renderAt('/')
    const toggle = screen.getByRole('button', { name: 'Collapse menu' })
    expect(toggle).toHaveAttribute('aria-pressed', 'false')
    await userEvent.click(toggle)
    expect(screen.getByRole('button', { name: 'Expand menu' })).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByRole('link', { name: 'Policy Advisor' })).toBeInTheDocument()
    expect(localStorage.getItem('hc360.nav.collapsed')).toBe('1')
    first.unmount()
    renderAt('/')
    expect(screen.getByRole('button', { name: 'Expand menu' })).toBeInTheDocument()
  })
})
