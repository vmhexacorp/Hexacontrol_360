import { useEffect, useState, type ReactNode } from 'react'
import { InteractionType } from '@azure/msal-browser'
import { MsalAuthenticationTemplate, MsalProvider, useMsal } from '@azure/msal-react'
import { USE_MOCK, setTokenProvider } from '../api/client'
import { apiScope, getMsalInstance } from '../auth/msalConfig'

function TokenBridge({ children }: { children: ReactNode }) {
  const { instance, accounts } = useMsal()
  useEffect(() => {
    setTokenProvider(async () => {
      const account = accounts[0]
      if (!account) return null
      const r = await instance.acquireTokenSilent({ scopes: [apiScope], account })
      return r.accessToken
    })
    return () => setTokenProvider(null)
  }, [instance, accounts])
  return <>{children}</>
}

function HostedGate({ children }: { children: ReactNode }) {
  const [ready, setReady] = useState(false)
  const msal = getMsalInstance()
  useEffect(() => {
    let live = true
    void msal.initialize().then(() => live && setReady(true))
    return () => { live = false }
  }, [msal])
  if (!ready) return <p style={{ padding: 24 }}>Signing in…</p>
  return (
    <MsalProvider instance={msal}>
      <MsalAuthenticationTemplate
        interactionType={InteractionType.Redirect}
        authenticationRequest={{ scopes: [apiScope] }}
        loadingComponent={() => <p style={{ padding: 24 }}>Signing in…</p>}
        errorComponent={({ error }) => (
          <div role="alert" style={{ padding: 24 }}>
            <p>Sign-in failed. Reload to try again.</p>
            {error && (
              <pre style={{ whiteSpace: 'pre-wrap', fontSize: 12 }}>
                {error.errorCode}: {error.errorMessage}
              </pre>
            )}
          </div>
        )}
      >
        <TokenBridge>{children}</TokenBridge>
      </MsalAuthenticationTemplate>
    </MsalProvider>
  )
}

/** Local verification against a Dev-auth backend only. import.meta.env.DEV is false in production builds, so this can never skip sign-in when hosted. */
const SKIP_AUTH = import.meta.env.DEV && import.meta.env.VITE_SKIP_AUTH === 'true'

/** Hosted builds require Entra sign-in (NFR-04). Mock mode (local dev only) skips it. */
export function AuthGate({ children }: { children: ReactNode }) {
  return USE_MOCK || SKIP_AUTH ? <>{children}</> : <HostedGate>{children}</HostedGate>
}
