import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

// The Android app: the session comes in the answer, is kept in the key store and sent in a header.

const store = vi.hoisted(() => ({ session: null as string | null, broken: false }))
vi.mock('../native/app', () => ({ isNativeApp: true }))
vi.mock('../native/secureStorage', () => ({
  readSecureSession: () => (store.broken ? Promise.reject(new Error('key store')) : Promise.resolve(store.session)),
  writeSecureSession: (token: string | null) => {
    if (store.broken) return Promise.reject(new Error('key store'))
    store.session = token
    return Promise.resolve()
  },
}))

const { changePassword, getSession, removeDevice, resetAccountClient, signIn, signOut } = await import('./api')

const user = { key: 'a', email: 'ada@example.org', createdAt: '2026-12-26T10:00:00Z' }
const about = { accounts: true, registration: true, contactEmail: null, csrfToken: null }
const sent: (string | undefined)[] = []
let answers: Response[] = []
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status })
const localStorage = { getItem: vi.fn(), setItem: vi.fn(), removeItem: vi.fn() }

beforeEach(() => {
  Object.assign(store, { session: null, broken: false })
  sent.length = 0
  resetAccountClient()
  vi.stubGlobal('window', { localStorage })
  vi.stubGlobal('localStorage', localStorage)
  vi.stubGlobal('fetch', (_: string, init: RequestInit) => {
    const headers = init.headers as Record<string, string>
    expect(headers['X-CSRF-Token']).toBeUndefined()
    sent.push(headers.Authorization)
    return Promise.resolve(answers.shift()!)
  })
})
afterEach(() => vi.unstubAllGlobals())

describe('the account client in the app', () => {
  it('keeps the session in the key store, takes over a new one and forgets it at the end', async () => {
    answers = [
      json({ user, csrfToken: null, token: 'one' }), new Response(null, { status: 204 }),
      json({ user, csrfToken: null, token: 'two' }), new Response(null, { status: 204 }),
    ]

    await signIn('ada@example.org', 'pass', true)
    expect(store.session).toBe('one')
    await removeDevice('a')
    await changePassword('pass', 'another', 'en')
    expect(store.session).toBe('two')
    await signOut()

    expect(store.session).toBeNull()
    expect(sent).toEqual([undefined, 'Bearer one', 'Bearer one', 'Bearer two'])
    expect(localStorage.setItem).not.toHaveBeenCalled()
  })

  it('is still signed in after a restart, until the server says otherwise', async () => {
    store.session = 'kept'
    answers = [json({ ...about, user }), json({ ...about, user: null })]

    expect((await getSession()).user).toEqual(user)
    expect(store.session).toBe('kept')
    expect((await getSession()).user).toBeNull()
    expect(sent).toEqual(['Bearer kept', 'Bearer kept'])
    expect(store.session).toBeNull()
  })

  it('works until it is closed if the key store does not', async () => {
    store.broken = true
    answers = [json({ ...about, user: null }), json({ user, csrfToken: null, token: 'one' }), new Response(null, { status: 204 })]

    await getSession()
    await signIn('ada@example.org', 'pass', true)
    await removeDevice('a')

    expect(sent).toEqual([undefined, undefined, 'Bearer one'])
  })
})
