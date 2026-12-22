import { useMsal } from '@azure/msal-react'
import { USE_MOCK } from '../api/client'
import type { Role } from '../api/types'

const MOCK_ROLE = (import.meta.env.VITE_MOCK_ROLE as Role | undefined) ?? 'ProductAdmin'

function useMockRoles(): Role[] {
  return [MOCK_ROLE]
}

function useMsalRoles(): Role[] {
  const { accounts } = useMsal()
  const claims = accounts[0]?.idTokenClaims as { roles?: Role[] } | undefined
  return claims?.roles ?? []
}

// USE_MOCK is a build-time constant, so the same hook runs on every render.
export const useRoles = USE_MOCK ? useMockRoles : useMsalRoles

export function useCan() {
  const roles = useRoles()
  return {
    decide: roles.includes('Consultant') || roles.includes('ProductAdmin'),
    exportReport: roles.includes('Consultant') || roles.includes('ProductAdmin'),
  }
}
