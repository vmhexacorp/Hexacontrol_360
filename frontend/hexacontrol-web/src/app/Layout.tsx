import { NavLink, Outlet } from 'react-router-dom'
import styles from './Layout.module.css'
import { routes } from './routes'
import { useTenant } from '../api/hooks'

export function Layout() {
  // While /tenant is pending show a neutral "connecting" message; only claim sample data once it answers.
  const tenant = useTenant()
  const connecting = tenant.isPending
  const live = tenant.data?.syntheticData === false
  return (
    <>
      <a className="skip" href="#main">Skip to content</a>
      <header className={styles.top}>
        <div className={styles.brand}>Hexa<span>Control 360</span></div>
        <div className={styles.meta}>{connecting ? 'Connecting to your tenant…' : live ? 'Live tenant (read-only) · Recommendation-first' : 'Demo mode · Sample data · Recommendation-first'}</div>
      </header>
      <nav className={styles.nav} aria-label="Primary">
        {routes.map(r => (
          <NavLink key={r.path} to={r.path} end={r.end}>{r.label}</NavLink>
        ))}
      </nav>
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
    </>
  )
}

