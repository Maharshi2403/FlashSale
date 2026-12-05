// The FlashSale API is the SAML service provider: it signs users in with Okta and keeps
// the session in an HttpOnly cookie. The UI never sees tokens; it just sends the cookie.
// In dev, Vite proxies /api, /auth and /Saml2 to the API so everything is same-origin.

export interface Session {
  username: string
  email?: string | null
  displayName?: string | null
  isAdmin: boolean
}

export class UnauthorizedError extends Error {
  constructor() {
    super('Your session has expired. Sign in again.')
  }
}

export function login(returnUrl = window.location.pathname + window.location.search) {
  window.location.assign(`/auth/login?returnUrl=${encodeURIComponent(returnUrl)}`)
}

export async function logout() {
  await fetch('/auth/logout', {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'X-CSRF': '1' },
  })
}

export async function getSession(): Promise<Session | null> {
  const response = await fetch('/auth/me', {
    credentials: 'same-origin',
    headers: { Accept: 'application/json' },
  })

  if (response.status === 401) return null
  if (!response.ok) throw new Error(`Unable to load your session (${response.status}).`)
  return response.json() as Promise<Session>
}

export async function apiRequest<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers)
  headers.set('Accept', 'application/json')
  headers.set('X-CSRF', '1')

  const response = await fetch(path, {
    ...init,
    credentials: 'same-origin',
    headers,
  })

  if (response.status === 401) throw new UnauthorizedError()
  if (!response.ok) {
    throw new Error((await readErrorDetail(response)) || `API request failed (${response.status}).`)
  }

  if (response.status === 204) return undefined as T
  return response.json() as Promise<T>
}

// Validation errors come back as a JSON-encoded string (or plain text); surface them as-is.
async function readErrorDetail(response: Response): Promise<string> {
  const text = await response.text().catch(() => '')
  try {
    const parsed: unknown = JSON.parse(text)
    return typeof parsed === 'string' ? parsed : ''
  } catch {
    return text.length < 200 ? text : ''
  }
}
