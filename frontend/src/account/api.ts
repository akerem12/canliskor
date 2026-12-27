// The visitor's account, asked of the server.
//
// On the website the session is in a cookie no script can read; the browser sends it by itself. So that another
// site's page can't make use of that, whatever changes something also shows a token the server gave this page. The
// token is kept in memory only.
//
// The Android app's pages have another origin, where such a cookie wouldn't be sent. The app gets the session itself,
// keeps it in the phone's key store and sends it in a header.

import { apiUrl } from '../api/base'
import { retryAfterOf } from '../api/http'
import { getLiveConnection } from '../live/liveConnection'
import { isNativeApp } from '../native/app'
import { readSecureSession, writeSecureSession } from '../native/secureStorage'
import type { Bootstrap } from './accountData'
import type { TransferAnswer, TransferPayload } from './transfer'

export interface User {
  /** Tells accounts apart on this device. It stands for nothing else and opens nothing. */
  key: string
  email: string
  createdAt: string
}

export interface SessionInfo {
  /** False if this server has no accounts at all. */
  accounts: boolean
  /** False if it can't send mails: nobody new, and no forgotten passwords. */
  registration: boolean
  contactEmail: string | null
  user: User | null
}

/** A browser or phone that is signed in, or that the account's notifications go to. */
export interface AccountDevice {
  id: string
  platform: 'web' | 'android'
  name: string | null
  createdAt: string
  lastSeenAt: string
  sessions: number
  hasNotifications: boolean
  isCurrent: boolean
}

/** What went wrong, as a code the dictionaries have words for (account.problems). */
export class AccountError extends Error {
  readonly code: string
  /** The answer's HTTP status; 0 if there was none. */
  readonly status: number
  /** How long the server wants to be left alone, if it said so. */
  readonly retryAfterMs: number | null

  constructor(code: string, status = 0, retryAfterMs: number | null = null) {
    super(`The account request failed: ${code}`)
    this.name = 'AccountError'
    this.code = code
    this.status = status
    this.retryAfterMs = retryAfterMs
  }
}

/** Generous enough for a sleeping server on Render's free plan. */
const RequestTimeoutMs = 30_000

let csrfToken: string | null = null

/** The app's session once it has been read; undefined before that. */
let appSession: string | null | undefined

let onSignedOut: (() => void) | null = null

/** Called whenever the server says that there is no session any more, whatever was being asked. */
export function listenForSignOut(listener: () => void): () => void {
  onSignedOut = listener
  return () => {
    if (onSignedOut === listener) onSignedOut = null
  }
}

async function readAppSession(): Promise<string | null> {
  if (appSession === undefined) {
    // A key store that can't be read (it happens after a phone was restored) means signing in again, not an app that
    // never gets anywhere.
    appSession = await readSecureSession().catch(() => null)
  }
  return appSession ?? null
}

async function keepAppSession(session: string | null) {
  appSession = session
  // Not kept: then it holds until the app is closed.
  await writeSecureSession(session).catch(() => {})
}

async function forgetSession() {
  csrfToken = null
  if (isNativeApp) await keepAppSession(null)
}

async function send(method: string, path: string, body?: object, extra?: Record<string, string>): Promise<Response> {
  const headers: Record<string, string> = { ...extra }
  if (body) headers['Content-Type'] = 'application/json'
  if (isNativeApp) {
    const session = await readAppSession()
    if (session) headers.Authorization = `Bearer ${session}`
  } else if (csrfToken && method !== 'GET') {
    headers['X-CSRF-Token'] = csrfToken
  }
  // So that this page isn't told about what it did itself.
  const connection = method === 'GET' ? null : getLiveConnection()
  if (connection) headers['X-Live-Connection'] = connection

  try {
    return await fetch(apiUrl(path), {
      method,
      headers,
      body: body && JSON.stringify(body),
      cache: 'no-store',
      signal: AbortSignal.timeout(RequestTimeoutMs),
    })
  } catch {
    throw new AccountError('offline')
  }
}

async function codeOf(response: Response): Promise<string> {
  try {
    const { code } = (await response.json()) as { code?: unknown }
    if (typeof code === 'string') return code
  } catch {
    // Not from our endpoints: a proxy's page, or the rate limiter, which answers without a body.
  }
  return response.status === 429 ? 'too_many_requests' : response.status === 404 ? 'not_found' : response.status >= 502 ? 'unavailable' : 'unexpected'
}

async function request(method: string, path: string, body?: object, extra?: Record<string, string>): Promise<Response> {
  let response = await send(method, path, body, extra)
  if (response.ok) return response

  let code = await codeOf(response)
  if (code === 'csrf') {
    // The session was replaced in another tab since this page was loaded.
    const { csrfToken: fresh } = (await (await request('GET', '/api/auth/csrf')).json()) as { csrfToken: string }
    csrfToken = fresh
    response = await send(method, path, body, extra)
    if (response.ok) return response
    code = await codeOf(response)
  }

  if (code === 'signed_out') {
    await forgetSession()
    onSignedOut?.()
  }
  throw new AccountError(code, response.status, retryAfterOf(response))
}

const post = (path: string, body?: object) => request('POST', path, body)

/** Who is signed in. Throws if the server can't say, which is not the same as nobody. */
export async function getSession(): Promise<SessionInfo> {
  const session = (await (await request('GET', '/api/auth/session')).json()) as SessionInfo & { csrfToken: string | null }
  csrfToken = session.csrfToken
  if (isNativeApp && !session.user && (await readAppSession())) await forgetSession()
  return { accounts: session.accounts, registration: session.registration, contactEmail: session.contactEmail, user: session.user }
}

async function signedIn(response: Response): Promise<User> {
  const answer = (await response.json()) as { user: User; csrfToken: string | null; token: string | null }
  csrfToken = answer.csrfToken
  if (isNativeApp) await keepAppSession(answer.token)
  return answer.user
}

export const signIn = async (email: string, password: string, remember: boolean) =>
  signedIn(await post('/api/auth/login', { email, password, remember }))

export const verifyEmail = async (token: string, password: string, remember: boolean) =>
  signedIn(await post('/api/auth/verify-email', { token, password, remember }))

export const changePassword = async (currentPassword: string, newPassword: string, language: string) =>
  signedIn(await post('/api/auth/change-password', { currentPassword, newPassword, language }))

export async function register(email: string, password: string, language: string) {
  await post('/api/auth/register', { email, password, language })
}

export async function resendVerification(email: string, language: string) {
  await post('/api/auth/resend-verification', { email, language })
}

export async function forgotPassword(email: string, language: string) {
  await post('/api/auth/forgot-password', { email, language })
}

export async function resetPassword(token: string, password: string, language: string) {
  await post('/api/auth/reset-password', { token, password, language })
}

/** Ends the session on the server. If that can't be reached it throws, and the session is still there. */
export async function signOut() {
  await post('/api/auth/logout')
  await forgetSession()
}

export async function signOutEverywhere() {
  await post('/api/auth/logout-all')
  await forgetSession()
}

export async function deleteAccount(password: string) {
  await request('DELETE', '/api/me', { password })
  await forgetSession()
}

export const getDevices = async () => (await (await request('GET', '/api/me/devices')).json()) as AccountDevice[]

export async function removeDevice(deviceId: string) {
  await request('DELETE', `/api/me/devices/${encodeURIComponent(deviceId)}`)
}

/** Everything the server has about the account, as the text of a JSON file. */
export const exportAccount = async () => (await request('GET', '/api/me/export')).text()

/** Everything a page needs of the account, in one go. */
export const getBootstrap = async () => (await (await request('GET', '/api/me/bootstrap')).json()) as Bootstrap

/** One change to the account's own data; see accountServer.ts. */
export const changeAccount = (method: 'PUT' | 'PATCH' | 'DELETE', path: string, body?: object) => request(method, path, body)

/** Carries over what this device had. Asked again with the same id, the server answers the same and adds nothing. */
export const sendTransfer = async (importId: string, payload: TransferPayload) =>
  (await (await post('/api/me/import', { importId, ...payload })).json()) as TransferAnswer

/** From now on the page with this live connection hears when the account is changed elsewhere. */
export async function followAccount(connectionId: string) {
  await post('/api/me/live', { connectionId })
}

/** Makes this device's notifications the account's. The secret proves that it is this very device. */
export const linkPush = (id: string, secret: string, subscription: object) =>
  request('PUT', `/api/me/push/${encodeURIComponent(id)}`, subscription, { 'X-Push-Secret': secret })

/** For tests: as if the page had just been loaded. */
export function resetAccountClient() {
  csrfToken = null
  appSession = undefined
  onSignedOut = null
}
