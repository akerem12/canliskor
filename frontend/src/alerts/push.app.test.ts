import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { resetDeviceStorage } from '../deviceStorage'
import type { PushWishes } from './alerts'
import { accountWishes } from './alerts'
import { resetPush, SubscriptionStorageKey, syncPush } from './push'

// The Android app: Capacitor's plugins and the server are played by the test, everything between them is real.

type Listener = (event: { value?: string; data?: unknown }) => void

const phone = vi.hoisted(() => ({
  token: 'token-1',
  listeners: new Map<string, (event: never) => void>(),
  shown: [] as unknown[],
  unregistered: 0,
}))

vi.mock('../native/app', () => ({ isNativeApp: true }))
vi.mock('../native/secureStorage', () => ({ readSecureSession: async () => 'the-session', writeSecureSession: async () => {} }))
vi.mock('@capacitor/local-notifications', () => ({
  LocalNotifications: { addListener: async () => {}, schedule: async (notification: unknown) => { phone.shown.push(notification) } },
}))
vi.mock('@capacitor/push-notifications', () => ({
  PushNotifications: {
    createChannel: async () => {},
    addListener: async (name: string, listener: (event: never) => void) => { phone.listeners.set(name, listener) },
    register: async () => { (phone.listeners.get('registration') as Listener)({ value: phone.token }) },
    unregister: async () => { phone.unregistered++ },
  },
}))

const receive = (data: unknown) => (phone.listeners.get('pushNotificationReceived') as Listener)({ data })

const wishes: PushWishes = {
  language: 'tr', teamIds: ['432'], matchIds: [], mutedMatchIds: [], players: [], kickoffReminder: true, lineupAlerts: true,
}

const Path = '/api/push/subscriptions'
let stored: Map<string, string>

/** @param deliver Whether Firebase brings the claim to the phone; it does so before the server's answer is there. */
function stubServer(answers: Record<string, number[]> = {}, deliver = true) {
  const calls: string[] = []
  let made = 0
  vi.stubGlobal('fetch', async (url: string, init: RequestInit) => {
    const method = init.method!
    calls.push(`${method} ${url} ${new Headers(init.headers).get('X-Push-Secret') ?? '-'}`)
    const status = answers[method]?.shift()
    if (status) return new Response(null, { status })
    if (method === 'POST') {
      made++
      if (deliver) receive({ subscriptionId: `id-${made}`, subscriptionSecret: `secret-${made}` })
      return Response.json({ status: 'verify' }, { status: 202 })
    }
    return method === 'PUT' ? Response.json({ storage: 'stored' }) : new Response(null, { status: 204 })
  })
  return calls
}

const saved = () => JSON.parse(stored.get(SubscriptionStorageKey) ?? 'null') as unknown

beforeEach(() => {
  resetPush()
  resetDeviceStorage()
  stored = new Map()
  phone.token = 'token-1'
  phone.shown = []
  phone.unregistered = 0
  vi.stubGlobal('window', {
    localStorage: {
      getItem: (key: string) => stored.get(key) ?? null,
      setItem: (key: string, value: string) => stored.set(key, value),
      removeItem: (key: string) => stored.delete(key),
    },
  })
})
afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('syncPush in the app', () => {
  it('makes a phone the account’s once the phone has proved itself, and a new token too', async () => {
    const Mine = '/api/me/push'
    const calls = stubServer()

    await syncPush(accountWishes('tr'), 'ada')
    phone.token = 'token-2'
    await syncPush(accountWishes('tr'), 'ada')

    expect(calls).toEqual([
      `POST ${Path} -`, `PUT ${Path}/id-1 secret-1`, `PUT ${Mine}/id-1 secret-1`,
      `POST ${Path} -`, `PUT ${Path}/id-2 secret-2`, `PUT ${Mine}/id-2 secret-2`, `DELETE ${Path}/id-1 secret-1`,
    ])
  })

  it('takes the secret from the silent message and shows nothing', async () => {
    stored.set('canliskor.pushToken.v1', 'token-1')
    const calls = stubServer()

    await syncPush(wishes)
    resetPush() // The next visit.
    await syncPush(wishes)

    expect(calls).toEqual([`POST ${Path} -`, `PUT ${Path}/id-1 secret-1`, `PUT ${Path}/id-1 secret-1`])
    expect(saved()).toEqual({ id: 'id-1', secret: 'secret-1', boundTo: 'token-1' })
    expect(stored.has('canliskor.pushToken.v1')).toBe(false)
    expect(phone.shown).toEqual([])
  })

  it('still shows what is meant for the visitor', async () => {
    stubServer()
    await syncPush(wishes)

    receive({ title: 'Galatasaray [1] - 0 Rizespor', body: "12'", tag: '1:event:2', url: '/?league=tur.1&match=1' })

    expect(phone.shown).toHaveLength(1)
  })

  it('keeps nothing when the message does not come, and does not wait for ever', async () => {
    vi.useFakeTimers()
    const calls = stubServer({}, false)

    const done = syncPush(wishes)
    await vi.advanceTimersByTimeAsync(20_000)
    await done

    expect(calls).toEqual([`POST ${Path} -`])
    expect(saved()).toBeNull()

    // One that comes too late is still nothing to show.
    receive({ subscriptionId: 'late', subscriptionSecret: 'late' })
    expect(phone.shown).toEqual([])
  })

  it('registers a new token and ends the subscription of the old one', async () => {
    const calls = stubServer()
    await syncPush(wishes)
    phone.token = 'token-2'

    await syncPush(wishes)

    expect(calls.slice(2)).toEqual([`POST ${Path} -`, `PUT ${Path}/id-2 secret-2`, `DELETE ${Path}/id-1 secret-1`])
    expect(saved()).toEqual({ id: 'id-2', secret: 'secret-2', boundTo: 'token-2' })
  })

  it('keeps the old one while the new token cannot be confirmed', async () => {
    const calls = stubServer({ POST: [] })
    await syncPush(wishes)
    phone.token = 'token-2'

    const failing = stubServer({ POST: [503] })
    await syncPush(wishes)

    expect(calls).toHaveLength(2)
    expect(failing).toEqual([`POST ${Path} -`])
    expect(saved()).toMatchObject({ id: 'id-1' })
  })

  it('ends it with the secret, or without one by giving the token back', async () => {
    const calls = stubServer()
    await syncPush(wishes)
    await syncPush(null)
    expect(calls.at(-1)).toBe(`DELETE ${Path}/id-1 secret-1`)
    expect(phone.unregistered).toBe(0)

    stored.set('canliskor.pushToken.v1', 'token-1')
    await syncPush(null)
    resetPush() // The next visit.
    await syncPush(null)
    expect(phone.unregistered).toBe(1)
    expect(calls).toHaveLength(3)
  })
})
