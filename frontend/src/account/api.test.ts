import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AccountError, getSession, listenForSignOut, removeDevice, resetAccountClient, signIn, signOut } from './api'

const user = { key: 'a', email: 'ada@example.org', createdAt: '2026-12-26T10:00:00Z' }
const guest = { accounts: true, registration: true, contactEmail: null, user: null, csrfToken: null }

interface Call {
  method: string
  path: string
  headers: Record<string, string>
  body: unknown
}

const calls: Call[] = []
/** Answers in turn; anything beyond them is a mistake. */
let answers: (Response | Error)[] = []

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status })

beforeEach(() => {
  calls.length = 0
  answers = []
  resetAccountClient()
  vi.stubGlobal('fetch', (path: string, init: RequestInit) => {
    calls.push({ method: init.method!, path, headers: init.headers as Record<string, string>, body: init.body && JSON.parse(init.body as string) })
    const answer = answers.shift()
    if (!answer) throw new Error(`Unexpected request: ${path}`)
    return answer instanceof Error ? Promise.reject(answer) : Promise.resolve(answer)
  })
})
afterEach(() => vi.unstubAllGlobals())

const codeOf = (asking: Promise<unknown>) => asking.then(() => null, (e: unknown) => (e instanceof AccountError ? e.code : e))

describe('the account client on the website', () => {
  it('shows the token it was given on every change, and never a session', async () => {
    answers = [json({ user, csrfToken: 'one', token: null }), new Response(null, { status: 204 })]

    expect(await signIn('ada@example.org', 'pass', true)).toEqual(user)
    await removeDevice('a/b')

    expect(calls[0]).toMatchObject({ method: 'POST', path: '/api/auth/login', body: { email: 'ada@example.org', password: 'pass', remember: true } })
    expect(calls[1]).toMatchObject({ method: 'DELETE', path: '/api/me/devices/a%2Fb', headers: { 'X-CSRF-Token': 'one' } })
    expect(calls.every(call => !('Authorization' in call.headers))).toBe(true)
  })

  it('fetches a new token once if the old one is out of date', async () => {
    answers = [
      json({ ...guest, user, csrfToken: 'old' }),
      json({ code: 'csrf' }, 403), json({ csrfToken: 'new' }), new Response(null, { status: 204 }),
      json({ code: 'csrf' }, 403), json({ csrfToken: 'newer' }), json({ code: 'csrf' }, 403),
    ]
    await getSession()

    await removeDevice('a')
    expect(calls.map(call => call.headers['X-CSRF-Token'])).toEqual([undefined, 'old', undefined, 'new'])

    expect(await codeOf(removeDevice('a'))).toBe('csrf')
  })

  it('tells when the session is over, whatever was asked', async () => {
    const over = vi.fn()
    listenForSignOut(over)
    answers = [json({ code: 'signed_out' }, 401), json({ code: 'invalid_credentials' }, 401)]

    expect(await codeOf(removeDevice('a'))).toBe('signed_out')
    expect(over).toHaveBeenCalledTimes(1)
    // A wrong password is no session that ended.
    expect(await codeOf(signIn('ada@example.org', 'x', false))).toBe('invalid_credentials')
    expect(over).toHaveBeenCalledTimes(1)
  })

  it('keeps the session when the server could not end it', async () => {
    answers = [json({ user, csrfToken: 'one', token: null }), new TypeError('Failed to fetch'), new Response(null, { status: 204 })]
    await signIn('ada@example.org', 'pass', false)

    expect(await codeOf(signOut())).toBe('offline')
    await signOut()
    expect(calls[2].headers['X-CSRF-Token']).toBe('one')
  })

  it.each([
    [new Response('', { status: 429 }), 'too_many_requests'],
    [new Response('<html>', { status: 502 }), 'unavailable'],
    [json({ code: 'unavailable' }, 503), 'unavailable'],
    [new Response('', { status: 500 }), 'unexpected'],
    [new TypeError('Failed to fetch'), 'offline'],
  ])('does not take trouble for "nobody is signed in" (%#)', async (answer, code) => {
    answers = [answer]
    expect(await codeOf(getSession())).toBe(code)
  })
})
