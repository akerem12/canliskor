import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { resetAccountClient } from '../account/api'
import { resetDeviceStorage } from '../deviceStorage'
import type { PushWishes } from './alerts'
import { accountWishes } from './alerts'
import { deviceId, fromBase64Url, getPushState, resetPush, retryPush, SubscriptionStorageKey, syncPush, toBase64Url } from './push'

const Key = 'BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM'
const OtherKey = Key.replace('BNcR', 'BNcS')

const wishes: PushWishes = {
  language: 'tr', teamIds: ['432'], matchIds: [], mutedMatchIds: [], players: [], kickoffReminder: true, lineupAlerts: true,
}

function stubStorage(works = true) {
  const stored = new Map<string, string>()
  resetDeviceStorage()
  const refuse = () => { throw new Error('private mode') }
  vi.stubGlobal('window', {
    PushManager: class {},
    Notification: class {},
    localStorage: works
      ? {
          getItem: (key: string) => stored.get(key) ?? null,
          setItem: (key: string, value: string) => stored.set(key, value),
          removeItem: (key: string) => stored.delete(key),
        }
      : { getItem: refuse, setItem: refuse, removeItem: refuse },
  })
  return stored
}

/** The browser's side: one push address at a time, a new one after each unsubscribe(). */
function stubBrowser({ subscribed = false, tellsKey = true } = {}) {
  let made = 0
  let current: { endpoint: string } | null = null
  const make = () => {
    const endpoint = `https://web.push.apple.com/address-${++made}`
    const subscription = {
      endpoint,
      options: { applicationServerKey: tellsKey ? fromBase64Url(Key).buffer : null },
      toJSON: () => ({ endpoint, keys: { p256dh: 'p', auth: 'a' } }),
      unsubscribe: async () => {
        if (current === subscription) current = null
        return true
      },
    }
    current = subscription
    return subscription
  }
  if (subscribed) make()

  const registration = { pushManager: { getSubscription: async () => current, subscribe: async () => make() } }
  vi.stubGlobal('navigator', {
    serviceWorker: { register: async () => registration, getRegistration: async () => registration, ready: Promise.resolve(registration) },
    locks: { request: (_name: string, _options: object, run: () => Promise<void>) => run() },
  })
  return { address: () => current?.endpoint ?? null }
}

interface Call {
  method: string
  url: string
  secret: string | null
  body: Record<string, unknown> | undefined
}

/** The server's side. `answers` are used up first, in order; after that everything goes well. */
function stubServer(answers: { status: number; body?: unknown }[] = [], publicKey = Key) {
  const calls: Call[] = []
  let made = 0
  vi.stubGlobal('fetch', async (url: string, init: RequestInit = {}) => {
    if (url === '/api/push/key') return Response.json({ publicKey })
    const method = init.method ?? 'GET'
    calls.push({
      method, url,
      secret: new Headers(init.headers).get('X-Push-Secret'),
      body: init.body ? JSON.parse(init.body as string) as Record<string, unknown> : undefined,
    })
    const answer = answers.shift()
    if (answer) return new Response(answer.body ? JSON.stringify(answer.body) : null, { status: answer.status })
    if (method === 'POST') return Response.json({ status: 'active', id: `id-${++made}`, secret: `secret-${made}`, storage: 'stored' })
    return method === 'PUT' ? Response.json({ storage: 'stored' }) : new Response(null, { status: 204 })
  })
  return calls
}

const saved = (stored: Map<string, string>) => JSON.parse(stored.get(SubscriptionStorageKey) ?? 'null') as { id: string; secret: string } | null
const save = (stored: Map<string, string>, id = 'known', secret = 'its-secret') =>
  stored.set(SubscriptionStorageKey, JSON.stringify({ id, secret, boundTo: Key }))
const steps = (calls: Call[]) => calls.map(c => `${c.method} ${c.url} ${c.secret ?? '-'}`)

const Path = '/api/push/subscriptions'

afterEach(() => {
  resetPush()
  vi.unstubAllGlobals()
})

describe('deviceId', () => {
  it('is made once and then kept', () => {
    const stored = stubStorage()

    const first = deviceId()

    expect(first).toMatch(/^[0-9a-f-]{32,36}$/)
    expect(deviceId()).toBe(first)
    expect(stored.get('canliskor.deviceId.v1')).toBe(first)
  })

  it('still gives an id where nothing can be stored', () => {
    stubStorage(false)

    expect(deviceId()).toMatch(/^[0-9a-f-]{32,36}$/)
  })
})

describe('base64url', () => {
  it('turns a key into bytes and back', () => {
    expect(fromBase64Url(Key)).toHaveLength(65)
    expect(toBase64Url(fromBase64Url(Key))).toBe(Key)
    expect(toBase64Url(fromBase64Url(Key).buffer)).toBe(Key)
  })
})

describe('syncPush in a browser', () => {
  let stored: Map<string, string>
  beforeEach(() => {
    stored = stubStorage()
  })

  it('makes a subscription once and changes it with its secret from then on', async () => {
    stubBrowser()
    const calls = stubServer()

    await syncPush(wishes)
    await syncPush({ ...wishes, teamIds: ['436'] })

    expect(steps(calls)).toEqual([`POST ${Path} -`, `PUT ${Path}/id-1 secret-1`])
    expect(calls[1].body).toMatchObject({ endpoint: 'https://web.push.apple.com/address-1', teamIds: ['436'], deviceId: deviceId() })
    expect(saved(stored)).toMatchObject({ id: 'id-1', secret: 'secret-1' })
  })

  it('never puts the push address or the secret into a url', async () => {
    stubBrowser()
    const calls = stubServer()

    await syncPush(wishes)
    resetPush() // The next visit.
    await syncPush(wishes)
    await syncPush(null)

    expect(calls).toHaveLength(3)
    for (const { url } of calls) expect(url).not.toMatch(/push\.apple|address-|secret/)
  })

  it('takes over the subscription an older version made, with the push address it has', async () => {
    const browser = stubBrowser({ subscribed: true })
    stored.set('canliskor.pushEndpoint.v1', browser.address()!)
    const calls = stubServer()

    await syncPush(wishes)

    expect(steps(calls)).toEqual([`POST ${Path} -`])
    expect(calls[0].body).toMatchObject({ endpoint: 'https://web.push.apple.com/address-1' })
    expect([...stored.keys()].sort()).toEqual(['canliskor.deviceId.v1', SubscriptionStorageKey])
  })

  it('makes a new one if the server does not know it any more', async () => {
    stubBrowser({ subscribed: true })
    save(stored)
    const calls = stubServer([{ status: 404 }])

    await syncPush(wishes)

    expect(steps(calls)).toEqual([`PUT ${Path}/known its-secret`, `POST ${Path} -`])
    expect(saved(stored)).toMatchObject({ id: 'id-1', secret: 'secret-1' })
  })

  it.each([429, 500, 503])('keeps what it has when the server answers %i', async status => {
    stubBrowser({ subscribed: true })
    save(stored)
    const calls = stubServer([{ status }])

    await syncPush(wishes)

    expect(calls).toHaveLength(1)
    expect(saved(stored)).toMatchObject({ id: 'known', secret: 'its-secret' })
  })

  it('keeps the secret of one that is registered but not in the database yet', async () => {
    stubBrowser()
    stubServer([{ status: 202, body: { status: 'active', id: 'new', secret: 's', storage: 'pending' } }])

    await syncPush(wishes)

    expect(saved(stored)).toMatchObject({ id: 'new', secret: 's' })
  })

  it('gets another push address, once, if its own belongs to somebody else', async () => {
    const browser = stubBrowser({ subscribed: true })
    const calls = stubServer([{ status: 409 }])

    await syncPush(wishes)

    expect(calls.map(c => c.body?.endpoint)).toEqual(['https://web.push.apple.com/address-1', 'https://web.push.apple.com/address-2'])
    expect(browser.address()).toBe('https://web.push.apple.com/address-2')

    resetPush()
    const refused = stubServer([{ status: 409 }, { status: 409 }, { status: 409 }])
    await syncPush(wishes)
    expect(refused).toHaveLength(2)
  })

  it('subscribes anew after the server got another key', async () => {
    stubBrowser({ subscribed: true })
    save(stored)
    const calls = stubServer([], OtherKey)

    await syncPush(wishes)

    expect(steps(calls)).toEqual([`PUT ${Path}/known its-secret`])
    expect(calls[0].body).toMatchObject({ endpoint: 'https://web.push.apple.com/address-2' })
  })

  it('does not subscribe anew on every visit where the browser does not say which key it has', async () => {
    const browser = stubBrowser({ tellsKey: false })
    stubServer()

    await syncPush(wishes)
    resetPush() // The next visit.
    await syncPush(wishes)
    resetPush() // The next visit.
    await syncPush(wishes)

    expect(browser.address()).toBe('https://web.push.apple.com/address-1')
  })

  it('ends it when nothing is wanted any more', async () => {
    stubBrowser({ subscribed: true })
    save(stored)
    const calls = stubServer()

    await syncPush(null)
    resetPush() // The next visit.
    await syncPush(null)

    expect(steps(calls)).toEqual([`DELETE ${Path}/known its-secret`])
    expect(saved(stored)).toBeNull()
  })

  it.each([202, 503])('asks again next time if ending it was answered with %i', async status => {
    stubBrowser({ subscribed: true })
    save(stored)
    const calls = stubServer([{ status }])

    await syncPush(null)
    expect(saved(stored)).toMatchObject({ id: 'known' })
    await syncPush(null)

    expect(calls).toHaveLength(2)
    expect(saved(stored)).toBeNull()
  })

  it('gives the push address up if there is no secret to end its subscription with', async () => {
    const browser = stubBrowser({ subscribed: true })
    stored.set('canliskor.pushEndpoint.v1', browser.address()!)
    const calls = stubServer()

    await syncPush(null)

    expect(browser.address()).toBeNull()
    expect(calls).toEqual([])
    expect(stored.size).toBe(0)
  })

  it('works until the page is closed where nothing can be stored', async () => {
    stubStorage(false)
    stubBrowser()
    const calls = stubServer()

    await syncPush(wishes)
    resetPush() // The next visit.
    await syncPush(wishes)
    await syncPush(null)

    expect(steps(calls)).toEqual([`POST ${Path} -`, `PUT ${Path}/id-1 secret-1`, `DELETE ${Path}/id-1 secret-1`])
  })

  it('does not repeat what the server has in its database, until much later or if something is different', async () => {
    vi.useFakeTimers()
    stubBrowser()
    const calls = stubServer()
    await syncPush(wishes)
    for (let i = 0; i < 10; i++) await syncPush(wishes)
    expect(calls).toHaveLength(1)

    await syncPush({ ...wishes, teamIds: ['436'] })
    expect(calls).toHaveLength(2)
    vi.setSystemTime(Date.now() + 6 * 60 * 60_000)
    await syncPush({ ...wishes, teamIds: ['436'] })
    expect(calls).toHaveLength(3)
    vi.useRealTimers()
  })

  it('waits as long as a busy server asks for, then tries again by itself', async () => {
    vi.useFakeTimers()
    stubBrowser()
    let asked = 0
    vi.stubGlobal('fetch', async (url: string) => {
      if (url === '/api/push/key') return Response.json({ publicKey: Key })
      asked++
      return asked === 1
        ? new Response(null, { status: 429, headers: { 'Retry-After': '40' } })
        : Response.json({ id: 'id-1', secret: 's', storage: 'stored' })
    })
    await syncPush(wishes)
    await vi.advanceTimersByTimeAsync(39_000)
    expect(asked).toBe(1)
    await vi.advanceTimersByTimeAsync(1_000)
    expect([asked, getPushState()]).toEqual([2, 'fine'])
    vi.useRealTimers()
  })

  it('says so while the server stays away, never that it refused, and starts over when asked to', async () => {
    vi.useFakeTimers()
    stubBrowser()
    let asked = 0
    let isDown = true
    vi.stubGlobal('fetch', async (url: string) => {
      if (url === '/api/push/key') return Response.json({ publicKey: Key })
      asked++
      return isDown ? new Response(null, { status: 503 }) : Response.json({ id: 'id-1', secret: 's', storage: 'stored' })
    })
    await syncPush(wishes)
    expect(getPushState()).toBe('fine')
    await vi.advanceTimersByTimeAsync(60 * 60_000)
    expect([asked, getPushState()]).toEqual([5, 'retrying'])

    isDown = false
    await retryPush()
    expect([asked, getPushState()]).toEqual([6, 'fine'])
    vi.useRealTimers()
  })

  it('does not ask again what was refused for good', async () => {
    vi.useFakeTimers()
    stubBrowser()
    const calls = stubServer([{ status: 400 }])
    await syncPush(wishes)
    await vi.advanceTimersByTimeAsync(60 * 60_000)
    expect([calls.length, getPushState()]).toEqual([1, 'refused'])
    vi.useRealTimers()
  })

  it('is not held up for ever by a browser that never answers', async () => {
    vi.useFakeTimers()
    stubBrowser()
    vi.stubGlobal('navigator', { serviceWorker: { register: () => new Promise(() => {}) } })
    const stuck = syncPush(wishes)
    await vi.advanceTimersByTimeAsync(30_000)
    await stuck
    vi.useRealTimers()

    stubBrowser()
    const calls = stubServer()
    await syncPush(wishes)
    expect(calls).toHaveLength(1)
  })

  it('goes on after a failure', async () => {
    stubBrowser()
    vi.stubGlobal('fetch', async () => { throw new TypeError('offline') })
    await syncPush(wishes)

    const calls = stubServer()
    await syncPush(wishes)

    expect(calls).toHaveLength(1)
  })
})

describe('syncPush while somebody is signed in', () => {
  const Mine = '/api/me/push'
  const own = accountWishes('tr')
  let stored: Map<string, string>
  beforeEach(() => {
    stored = stubStorage()
    resetAccountClient()
  })

  it('makes a subscription that says nothing about the account, and links it with its secret', async () => {
    stubBrowser()
    const calls = stubServer()

    await syncPush(own, 'ada')
    resetPush() // The next visit.
    await syncPush(own, 'ada')

    expect(steps(calls)).toEqual([`POST ${Path} -`, `PUT ${Mine}/id-1 secret-1`, `PUT ${Mine}/id-1 secret-1`])
    expect(calls[0].body).toMatchObject({ teamIds: [], matchIds: [], mutedMatchIds: [], language: 'tr' })
  })

  it('links the subscription a guest had here', async () => {
    stubBrowser({ subscribed: true })
    save(stored)
    const calls = stubServer()

    await syncPush(own, 'ada')

    expect(steps(calls)).toEqual([`PUT ${Mine}/known its-secret`])
  })

  it('makes its own when the one here is another account’s', async () => {
    stubBrowser({ subscribed: true })
    save(stored, 'bobs', 'his-secret')
    const calls = stubServer([{ status: 404 }])

    await syncPush(own, 'ada')

    expect(steps(calls)).toEqual([`PUT ${Mine}/bobs his-secret`, `POST ${Path} -`, `PUT ${Mine}/id-1 secret-1`])
    expect(saved(stored)).toMatchObject({ id: 'id-1' })
  })

  it('starts anew as a guest after signing out, with what is on this device', async () => {
    stubBrowser()
    const calls = stubServer()
    await syncPush(own, 'ada')
    calls.length = 0

    // The server ended it with the session, so it doesn't know it any more.
    const later = stubServer([{ status: 404 }])
    await syncPush(wishes)

    expect(steps(later)).toEqual([`PUT ${Path}/id-1 secret-1`, `POST ${Path} -`])
    expect(later[1].body).toMatchObject({ teamIds: ['432'] })
  })

  it('keeps nothing as a guest without favourites', async () => {
    stubBrowser({ subscribed: true })
    save(stored)
    const calls = stubServer([{ status: 404 }])

    await syncPush(null)

    expect(steps(calls)).toEqual([`DELETE ${Path}/known its-secret`])
    expect(saved(stored)).toBeNull()
  })

  it('ends it when notifications are no longer allowed', async () => {
    stubBrowser({ subscribed: true })
    save(stored)
    const calls = stubServer()
    await syncPush(null, 'ada')
    expect(steps(calls)).toEqual([`DELETE ${Path}/known its-secret`])
  })

  it('goes on next time when the linking failed', async () => {
    stubBrowser()
    const calls = stubServer([{ status: 200, body: { status: 'active', id: 'id-1', secret: 'secret-1' } }, { status: 503 }])

    await syncPush(own, 'ada')
    resetPush() // The next visit.
    await syncPush(own, 'ada')

    expect(steps(calls)).toEqual([`POST ${Path} -`, `PUT ${Mine}/id-1 secret-1`, `PUT ${Mine}/id-1 secret-1`])
  })
})
