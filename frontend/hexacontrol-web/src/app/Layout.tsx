import { useState } from 'react'
import type { ReactNode } from 'react'
import { NavLink, Outlet, useLocation } from 'react-router-dom'
import styles from './Layout.module.css'
import { routes } from './routes'
import { useTenant } from '../api/hooks'

const COLLAPSE_KEY = 'hc360.nav.collapsed'
const readCollapsed = () => { try { return localStorage.getItem(COLLAPSE_KEY) === '1' } catch { return false } }

/** Simple line icons (no product logos). Decorative: the link text is the accessible name. */
const ICON: Record<string, ReactNode> = {
  '/': <><rect x="3" y="3" width="7" height="7" rx="1" /><rect x="14" y="3" width="7" height="7" rx="1" /><rect x="3" y="14" width="7" height="7" rx="1" /><rect x="14" y="14" width="7" height="7" rx="1" /></>,
  '/posture': <path d="M12 3 20 6v6c0 4.5-3.2 7.5-8 9-4.8-1.5-8-4.5-8-9V6Z" />,
  '/advisor': <path d="M4 5h16v11H9l-5 4Z" />,
  '/readiness': <><circle cx="12" cy="12" r="9" /><path d="m8 12 3 3 5-6" /></>,
  '/plan': <><path d="M9 6h11M9 12h11M9 18h11" /><path d="M4 6h.01M4 12h.01M4 18h.01" /></>,
  '/approval': <><rect x="5" y="4" width="14" height="17" rx="2" /><path d="m9 13 2 2 4-5M9 4V3h6v1" /></>,
  '/onboarding': <><path d="M9 7V3m6 4V3M7 7h10v5a5 5 0 0 1-10 0Z" /><path d="M12 17v4" /></>,
}

function NavIcon({ path }: { path: string }) {
  return (
    <svg className={styles.icon} width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true" focusable="false">
      {ICON[path]}
    </svg>
  )
}

export function Layout() {
  // While /tenant is pending show a neutral "connecting" message; only claim sample data once it answers.
  const tenant = useTenant()
  const connecting = tenant.isPending
  const live = tenant.data?.syntheticData === false
  const [collapsed, setCollapsed] = useState(readCollapsed)
  // The Policy Advisor has its own left and right panels, so it gets the slim menu on mid-size screens (see the CSS).
  const advisor = useLocation().pathname.startsWith('/advisor')
  const toggle = () => setCollapsed(c => { try { localStorage.setItem(COLLAPSE_KEY, c ? '0' : '1') } catch { /* private mode */ } return !c })
  return (
    <>
      <a className="skip" href="#main">Skip to content</a>
      <header className={styles.top}>
        <div className={styles.brand}>Hexa<span>Control 360</span></div>
        <div className={styles.meta}>{connecting ? 'Connecting to your tenant…' : live ? 'Live tenant (read-only) · Recommendation-first' : 'Demo mode · Sample data · Recommendation-first'}</div>
      </header>
      <div className={`${styles.shell}${collapsed ? ` ${styles.collapsed}` : ''}${advisor ? ` ${styles.railAuto}` : ''}`}>
        <nav className={styles.nav} aria-label="Primary">
          <ul>
            {routes.map(r => (
              <li key={r.path}>
                <NavLink to={r.path} end={r.end} title={r.label}>
                  <NavIcon path={r.path} />
                  <span className={styles.label}>{r.label}</span>
                </NavLink>
              </li>
            ))}
          </ul>
          <button type="button" className={styles.toggle} onClick={toggle} aria-pressed={collapsed}>
            <span aria-hidden="true">{collapsed ? '»' : '«'}</span>
            <span className={styles.label}>{collapsed ? 'Expand menu' : 'Collapse menu'}</span>
          </button>
        </nav>
        <div className={styles.content}>
          <div className={styles.banner} role="status">
            {connecting
              ? 'Connecting to your tenant and loading data. This can take a few moments.'
              : live
              ? 'Showing real data from your Microsoft 365 for identity (Entra), devices (Intune) and threat protection (Defender). Areas not yet connected show clearly labelled examples. View-only: nothing is changed.'
              : 'Showing example data for demonstration only. Nothing is connected or changed in your environment.'}
          </div>
          <main id="main" className={styles.main}><Outlet /></main>
          <div className="foot">
            {connecting ? '' : live ? 'Live read-only collection.' : 'Proof-of-concept.'} Final API coverage, licensing and write-back capability require
            validation against supported Microsoft interfaces and customer tenant configuration.
          </div>
        </div>
      </div>
    </>
  )
}
