import { PublicClientApplication, type Configuration } from '@azure/msal-browser'

// Public identifiers only; no secrets in client code.
const tenantId = import.meta.env.VITE_AZURE_TENANT_ID ?? ''
const clientId = import.meta.env.VITE_AZURE_CLIENT_ID ?? ''
export const apiScope = import.meta.env.VITE_API_SCOPE ?? ''

const config: Configuration = {
  auth: {
    clientId,
    authority: `https://login.microsoftonline.com/${tenantId}`,
    redirectUri: window.location.origin,
  },
  // sessionStorage by default (token cache only). Ask the security reviewer whether
  // 'memoryStorage' is preferred (NFR-06).
  cache: { cacheLocation: 'sessionStorage' },
}

let instance: PublicClientApplication | null = null
/** Lazy: mock/dev mode never constructs MSAL (an empty client id would throw). */
export function getMsalInstance() {
  instance ??= new PublicClientApplication(config)
  return instance
}
