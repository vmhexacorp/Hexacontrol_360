import type { ProblemDetails } from './types'
import { ApiError } from './errors'
import { mockRequest } from './mock'

export const USE_MOCK = import.meta.env.VITE_USE_MOCK === 'true'
const BASE = import.meta.env.VITE_API_BASE ?? ''

type TokenProvider = () => Promise<string | null>
let tokenProvider: TokenProvider | null = null
export function setTokenProvider(p: TokenProvider | null) {
  tokenProvider = p
}

export { ApiError }

async function request<T>(method: 'GET' | 'POST', path: string, body?: unknown): Promise<T> {
  if (USE_MOCK) return mockRequest<T>(method, path, body)

  const headers: Record<string, string> = { Accept: 'application/json' }
  if (body !== undefined) headers['Content-Type'] = 'application/json'
  const token = tokenProvider ? await tokenProvider() : null
  if (token) headers.Authorization = `Bearer ${token}`

  const res = await fetch(`${BASE}/api${path}`, {
    method,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  if (!res.ok) {
    let problem: ProblemDetails | null = null
    try {
      problem = (await res.json()) as ProblemDetails
    } catch {
      /* not ProblemDetails */
    }
    throw new ApiError(res.status, problem, problem?.title ?? `Request failed (${res.status})`)
  }
  return (await res.json()) as T
}

export const api = {
  get: <T>(path: string) => request<T>('GET', path),
  post: <T>(path: string, body?: unknown) => request<T>('POST', path, body),
}
