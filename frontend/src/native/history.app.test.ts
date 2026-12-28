import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { readHistory } from '../alerts/history'
import { stubDatabase } from '../testDatabase'
import { startNativeNotifications } from './notifications'

// The Android app: the phone is played by the test.

const phone = vi.hoisted(() => ({
  listeners: new Map<string, (event: never) => void>(),
  /** What stands among the phone's notifications. */
  delivered: [] as unknown[],
  whenActive: (() => {}) as (active: boolean) => void,
}))

vi.mock('./app', () => ({ isNativeApp: true, onAppActiveChange: (listener: (active: boolean) => void) => { phone.whenActive = listener } }))
vi.mock('@capacitor/local-notifications', () => ({ LocalNotifications: { addListener: async () => {}, schedule: async () => {} } }))
vi.mock('@capacitor/push-notifications', () => ({
  PushNotifications: {
    createChannel: async () => {},
    addListener: async (name: string, listener: (event: never) => void) => { phone.listeners.set(name, listener) },
    getDeliveredNotifications: async () => ({ notifications: phone.delivered }),
  },
}))

beforeEach(() => { stubDatabase() })
afterEach(() => vi.unstubAllGlobals())

const url = '/?league=tur.1&match=77'

it('lists what came while the app was closed, open, and what was tapped, each once', async () => {
  phone.delivered = [{ id: '1', tag: '77:kickoff', title: 'Maç başladı', body: 'A - B' }, { id: '2', title: 'No tag' }]
  startNativeNotifications('Maçlar')
  startNativeNotifications('Maçlar')
  await vi.waitFor(async () => expect(await readHistory()).toMatchObject([{ key: '77:kickoff', title: 'Maç başladı', url: null }]))

  const tell = (name: string, event: unknown) => (phone.listeners.get(name) as (event: unknown) => void)(event)
  tell('pushNotificationReceived', { data: { title: 'A 1 - 0 B', body: 'Gol', tag: '77:event:1', url } })
  await vi.waitFor(async () => expect(await readHistory()).toHaveLength(2))

  // Tapped, it says which page it leads to; coming back to the app adds nothing twice.
  vi.stubGlobal('window', { history: { pushState: () => {} }, dispatchEvent: () => {} })
  vi.stubGlobal('PopStateEvent', class {})
  tell('pushNotificationActionPerformed', { notification: { tag: '77:kickoff', title: 'Maç başladı', body: 'A - B', data: { url } } })
  await vi.waitFor(async () => expect((await readHistory()).find(({ key }) => key === '77:kickoff')?.url).toBe(url))
  phone.whenActive(true)
  await new Promise(resolve => setTimeout(resolve, 20))
  expect((await readHistory()).map(({ key }) => key).sort()).toEqual(['77:event:1', '77:kickoff'])
  expect((await readHistory()).find(({ key }) => key === '77:kickoff')?.url).toBe(url)
})
