import type { ProblemDetails } from './types'
import { ApiError } from './errors'
import { mockDownload, mockDownloadPost, mockRequest } from './mock'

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

/** Downloads a file (the CSV export). Same sign-in token as every other call; the file is not kept in the browser's storage. */
async function download(path: string): Promise<{ blob: Blob; filename: string }> {
  if (USE_MOCK) return mockDownload(path)
  const headers: Record<string, string> = {}
  const token = tokenProvider ? await tokenProvider() : null
  if (token) headers.Authorization = `Bearer ${token}`
  const res = await fetch(`${BASE}/api${path}`, { headers })
  if (!res.ok) {
    let problem: ProblemDetails | null = null
    try { problem = (await res.json()) as ProblemDetails } catch { /* not ProblemDetails */ }
    throw new ApiError(res.status, problem, problem?.title ?? `Request failed (${res.status})`)
  }
  const name = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(res.headers.get('Content-Disposition') ?? '')?.[1]
  return { blob: await res.blob(), filename: name ? decodeURIComponent(name) : 'export.csv' }
}

/** POST that returns a file (sign-in case export). The body carries the options; the file is not kept in browser storage. */
async function downloadPost(path: string, body: unknown): Promise<{ blob: Blob; filename: string }> {
  if (USE_MOCK) return mockDownloadPost(path, body)
  const headers: Record<string, string> = { 'Content-Type': 'application/json' }
  const token = tokenProvider ? await tokenProvider() : null
  if (token) headers.Authorization = `Bearer ${token}`
  const res = await fetch(`${BASE}/api${path}`, { method: 'POST', headers, body: JSON.stringify(body) })
  if (!res.ok) {
    let problem: ProblemDetails | null = null
    try { problem = (await res.json()) as ProblemDetails } catch { /* not ProblemDetails */ }
    throw new ApiError(res.status, problem, problem?.title ?? `Request failed (${res.status})`)
  }
  const name = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(res.headers.get('Content-Disposition') ?? '')?.[1]
  return { blob: await res.blob(), filename: name ? decodeURIComponent(name) : 'signin-case' }
}

export const api = {
  download,
  downloadPost,
  get: <T>(path: string) => request<T>('GET', path),
  post: <T>(path: string, body?: unknown) => request<T>('POST', path, body),
}
