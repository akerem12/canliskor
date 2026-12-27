// Push notifications: the ones the server sends, which arrive while the site is closed. This file keeps the server
// in step with what the visitor wants; public/sw.js shows them.
//
// Making a subscription gives this browser an id and a secret. Only with both can it be changed or ended, so nobody
// who merely learns a push address can switch someone's notifications off. The secret travels in a header, never in
// an address, where it would end up in logs.
//
// While somebody is signed in, the subscription is the account's: the server then goes by what the account follows,
// whichever device that was chosen on, and ends it with the session.

import { AccountError, linkPush } from '../account/api'
import { apiUrl } from '../api/base'
import { retryAfterOf } from '../api/http'
import { readDevice, writeDevice } from '../deviceStorage'
import { isNativeApp } from '../native/app'
import { awaitPushClaim, dropNativePushToken, nativePushToken } from '../native/notifications'
import { randomId } from '../randomId'
import type { PushWishes } from './alerts'

/** True in the Android app (Firebase delivers there) and in browsers that have Web Push. */
export const pushSupported = () =>
  isNativeApp
  || (typeof navigator !== 'undefined' && 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window)

export const SubscriptionStorageKey = 'canliskor.pushSubscription.v1'

/**
 * What versions without a secret kept: the phone's token, the browser's push address. Their subscriptions can't be
 * ended by id, so whoever has no secret gives up the address itself instead.
 */
export const LegacyStorageKeys = ['canliskor.pushToken.v1', 'canliskor.pushEndpoint.v1']

/** Generous enough for a sleeping server on Render's free plan. */
const RequestTimeoutMs = 30_000

/** For the browser's and the phone's own steps, which have no limit of their own; some never end without a network. */
const StepTimeoutMs = 30_000

/** For another tab to be done with the same: it may have to wait out a few of the above. */
const OtherTabTimeoutMs = 120_000

/** What the server has in its database it is only told again after this long; until then nothing can be lost. */
const ConfirmAgainMs = 6 * 60 * 60_000

/** After a failure that may be over soon. When these are used up, the page's next regular attempt has to do. */
const RetryAfterMs = [5_000, 20_000, 60_000, 5 * 60_000]

/** Why it didn't work. Only what is temporary is tried again: the same question would get the same refusal. */
class PushProblem extends Error {
  readonly isTemporary: boolean
  readonly retryAfterMs: number | null

  constructor(message: string, isTemporary: boolean, retryAfterMs: number | null = null) {
    super(message)
    this.name = 'PushProblem'
    this.isTemporary = isTemporary
    this.retryAfterMs = retryAfterMs
  }
}

async function within<T>(step: Promise<T>, what: string): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined
  try {
    return await Promise.race([step, new Promise<never>((_, reject) => {
      timer = setTimeout(() => reject(new PushProblem(`${what} took too long`, true)), StepTimeoutMs)
    })])
  } finally {
    clearTimeout(timer)
  }
}

/** Where the server has the subscription now. "memory": it has no database; "pending": it can't reach it right now. */
type Storage = 'stored' | 'memory' | 'pending'

/** The server's answer to a change. */
interface Answer {
  ok: boolean
  status: number
  retryAfterMs: number | null
  storage: Storage
}

const storageIn = async (response: Response) => ((await response.json()) as { storage: Storage }).storage

const answerOf = async (response: Response): Promise<Answer> => ({
  ok: response.ok,
  status: response.status,
  retryAfterMs: retryAfterOf(response),
  storage: response.ok ? await storageIn(response) : 'pending',
})

interface Credentials {
  id: string
  secret: string
  /** What the subscription was made for: the server's key in a browser, the phone's Firebase token in the app. */
  boundTo: string
}

function readCredentials(): Credentials | null {
  const stored = readDevice(SubscriptionStorageKey)
  if (stored === null) return null
  try {
    const { id, secret, boundTo } = JSON.parse(stored) as Partial<Record<keyof Credentials, unknown>>
    if (typeof id === 'string' && typeof secret === 'string' && typeof boundTo === 'string') return { id, secret, boundTo }
  } catch {
    // Damaged: as if there were none.
  }
  return null
}

/**
 * Where nothing can be stored it is known until the page is closed. After that the browser registers anew, which it
 * can, as it still has the keys of its push address.
 */
function writeCredentials(credentials: Credentials | null) {
  writeDevice(SubscriptionStorageKey, credentials && JSON.stringify(credentials))
  for (const key of LegacyStorageKeys) writeDevice(key, null)
}

/**
 * This browser's (or app's) own id, made up once and kept. Its push address can change, this can't: the server
 * counts what it has sent per device, so a phone that subscribes anew mid-match isn't told its half time twice.
 * It is a label only and gives no rights.
 */
const DeviceIdStorageKey = 'canliskor.deviceId.v1'

export function deviceId(): string {
  const known = readDevice(DeviceIdStorageKey)
  if (known) return known

  const made = randomId()
  writeDevice(DeviceIdStorageKey, made)
  return made
}

const Subscriptions = '/api/push/subscriptions'

function send(method: 'POST' | 'PUT' | 'DELETE', path: string, body?: object, secret?: string) {
  const headers: Record<string, string> = {}
  if (body) headers['Content-Type'] = 'application/json'
  if (secret) headers['X-Push-Secret'] = secret
  return fetch(apiUrl(path), {
    method,
    headers,
    body: body && JSON.stringify(body),
    signal: AbortSignal.timeout(RequestTimeoutMs),
  })
}

const change = async ({ id, secret }: Pick<Credentials, 'id' | 'secret'>, body: object) =>
  answerOf(await send('PUT', `${Subscriptions}/${encodeURIComponent(id)}`, body, secret))

/**
 * Changes what the server knows of the subscription; for an account, also whose it is.
 * @returns 404 if it isn't there any more, or is another account's.
 */
async function update(known: Credentials, body: object, forAccount: boolean): Promise<Answer> {
  if (!forAccount) return change(known, body)
  try {
    return await answerOf(await linkPush(known.id, known.secret, body))
  } catch (error) {
    if (!(error instanceof AccountError) || error.status === 0) throw error
    return { ok: false, status: error.status, retryAfterMs: error.retryAfterMs, storage: 'pending' }
  }
}

const failure = (what: string, { status, retryAfterMs }: Pick<Answer, 'status' | 'retryAfterMs'>) =>
  new PushProblem(`${what} the push subscription failed with ${status}`, status === 408 || status === 429 || status >= 500, retryAfterMs)

/** @returns True once the server has forgotten it for good; false if it should be asked again later. */
async function end({ id, secret }: Credentials): Promise<boolean> {
  const response = await send('DELETE', `${Subscriptions}/${encodeURIComponent(id)}`, undefined, secret)
  // 202: in effect, but the server's database couldn't be reached. If the server restarts first, it's back.
  if (response.status === 202) return false
  if (!response.ok && response.status !== 404) throw failure('Ending', { status: response.status, retryAfterMs: retryAfterOf(response) })
  return true
}

/** Straight after it was made; before that there is no secret to show. */
async function link(made: Credentials, body: object): Promise<Storage> {
  const answer = await update(made, body, true)
  if (!answer.ok) throw failure('Linking', answer)
  return answer.storage
}

/** The Android app: the phone is known to the server by its Firebase token. Permission is granted by now. */
async function syncApp(wishes: PushWishes | null, forAccount: boolean): Promise<Storage | null> {
  const known = readCredentials()
  if (!wishes) {
    if (known) {
      if (await end(known)) writeCredentials(null)
    } else if (LegacyStorageKeys.some(key => readDevice(key) !== null)) {
      // No secret to end it with. Without the token Firebase turns the server's messages away, and it forgets the phone.
      await within(dropNativePushToken(), "Giving the phone's token back")
      writeCredentials(null)
    }
    return null
  }

  const token = await within(nativePushToken(), "Asking for the phone's token")
  const body = { token, ...wishes, deviceId: deviceId() }

  if (known?.boundTo === token) {
    const answer = await update(known, body, forAccount)
    if (answer.ok) return answer.storage
    if (answer.status !== 404) throw failure('Changing', answer)
  }

  // Anyone could claim to have this token. The server therefore sends the id and the secret to the phone itself, as a
  // silent message, which may be here before the answer is.
  let storage: Storage
  const claim = awaitPushClaim()
  try {
    const response = await send('POST', Subscriptions, body)
    if (!response.ok) throw failure('Making', { status: response.status, retryAfterMs: retryAfterOf(response) })
    const received = await claim.received
    if (!received) throw new PushProblem('The message with the push subscription did not arrive', true)
    const confirmed = await change(received, body)
    if (!confirmed.ok) throw failure('Confirming', confirmed)
    const made = { ...received, boundTo: token }
    writeCredentials(made)
    storage = forAccount ? await link(made, body) : confirmed.storage
  } finally {
    claim.cancel()
  }

  // Firebase gave the phone a new token: the old one would only collect notifications nobody sees.
  if (known && known.boundTo !== token) await end(known).catch(() => {})
  return storage
}

/** "SGVsbG8_" ↔ bytes: keys travel as base64url. */
export function toBase64Url(bytes: ArrayBuffer | Uint8Array): string {
  const view = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes)
  return btoa(String.fromCharCode(...view)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
}

export function fromBase64Url(text: string): Uint8Array<ArrayBuffer> {
  const binary = atob(text.replace(/-/g, '+').replace(/_/g, '/'))
  return Uint8Array.from(binary, char => char.charCodeAt(0))
}

const subscribe = (registration: ServiceWorkerRegistration, publicKey: string) =>
  within(registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: fromBase64Url(publicKey) }), 'Asking for a push address')

const unsubscribe = (subscription: PushSubscription) => within(subscription.unsubscribe(), 'Giving a push address up')

/**
 * Changes the subscription this browser has, or makes one.
 * @returns Null if the push address belongs to somebody else's subscription.
 */
async function tell(subscription: PushSubscription, wishes: PushWishes, publicKey: string, forAccount: boolean): Promise<Storage | null> {
  const body = { ...subscription.toJSON(), ...wishes, deviceId: deviceId() }
  const known = readCredentials()
  if (known) {
    const answer = await update(known, body, forAccount)
    if (answer.ok) {
      writeCredentials({ ...known, boundTo: publicKey })
      return answer.storage
    }
    if (answer.status === 409) return null
    if (answer.status !== 404) throw failure('Changing', answer)
    // The server doesn't know it (any more): make a new one.
  }

  const response = await send('POST', Subscriptions, body)
  if (response.status === 409) return null
  if (!response.ok) throw failure('Making', { status: response.status, retryAfterMs: retryAfterOf(response) })
  const { id, secret, storage } = (await response.json()) as { id: string; secret: string; storage: Storage }
  const made = { id, secret, boundTo: publicKey }
  writeCredentials(made)
  return forAccount ? link(made, body) : storage
}

/** The browser's push address; undefined if it has none. Asks nobody but the browser. */
async function subscriptionHere() {
  const registration = await within(navigator.serviceWorker.getRegistration(), 'Looking for the service worker')
  return (registration && (await within(registration.pushManager.getSubscription(), 'Looking for a push address'))) ?? undefined
}

async function syncBrowser(wishes: PushWishes | null, forAccount: boolean): Promise<Storage | null> {
  if (!wishes) {
    // Nothing wanted (any more): if this browser was subscribed, the server forgets it.
    const known = readCredentials()
    if (known) {
      if (await end(known)) writeCredentials(null)
      return null
    }
    // A push address but no secret to end its subscription with (made by an older version, or the storage was
    // cleared). Without the address the push service turns messages away, and the server forgets it at the next one.
    const unwanted = await subscriptionHere()
    if (unwanted) await unsubscribe(unwanted)
    writeCredentials(null)
    return null
  }

  const registration = await within(navigator.serviceWorker.register('/sw.js'), 'Registering the service worker')
  await within(navigator.serviceWorker.ready, 'Starting the service worker')

  const keyResponse = await fetch(apiUrl('/api/push/key'), { signal: AbortSignal.timeout(RequestTimeoutMs) })
  if (!keyResponse.ok) throw failure('Asking for the key of', { status: keyResponse.status, retryAfterMs: retryAfterOf(keyResponse) })
  const { publicKey } = (await keyResponse.json()) as { publicKey: string }

  // A subscription only works with the server key it was made for; after the key changed, a new one is needed. Not
  // every browser says which key that was; then what was noted down on making it counts.
  let subscription = await within(registration.pushManager.getSubscription(), 'Looking for a push address')
  if (subscription) {
    const subscribedKey = subscription.options.applicationServerKey
    const madeFor = subscribedKey ? toBase64Url(subscribedKey) : readCredentials()?.boundTo
    if (madeFor !== publicKey) {
      await unsubscribe(subscription)
      subscription = null
    }
  }
  subscription ??= await subscribe(registration, publicKey)

  const storage = await tell(subscription, wishes, publicKey, forAccount)
  if (storage) return storage

  // Somebody else's subscription holds this address, with other keys. A new address belongs to nobody yet.
  await unsubscribe(subscription)
  const second = await tell(await subscribe(registration, publicKey), wishes, publicKey, forAccount)
  if (!second) throw new PushProblem('The push address was refused twice', false)
  return second
}

async function run(wishes: PushWishes | null, forAccount: boolean): Promise<Storage | null> {
  if (isNativeApp) return syncApp(wishes, forAccount)
  if (!pushSupported()) return null
  if (!('locks' in navigator)) return syncBrowser(wishes, forAccount)
  // Two tabs opening together would otherwise both make a subscription, and one would keep a secret that's no good.
  return navigator.locks.request('canliskor.push', { signal: AbortSignal.timeout(OtherTabTimeoutMs) }, () => syncBrowser(wishes, forAccount))
}

const addressHere = async () =>
  isNativeApp ? within(nativePushToken(), "Asking for the phone's token") : (await subscriptionHere())?.endpoint

/** What the server is known to have in its database, for whom and at which address. */
let confirmed: { wish: string; address: string | undefined; until: number } | null = null

async function sync(wishes: PushWishes | null, owner: string | null) {
  const wish = JSON.stringify([wishes, owner])
  if (confirmed?.wish === wish && Date.now() < confirmed.until && readCredentials() !== null && (await addressHere()) === confirmed.address) return

  confirmed = null
  if ((await run(wishes, owner !== null)) === 'stored') {
    confirmed = { wish, address: await addressHere(), until: Date.now() + ConfirmAgainMs }
  }
}

/**
 * How it stands with the server. "retrying": it couldn't be told, repeatedly, and will be again. "refused": it doesn't
 * take this subscription, or the browser gives no push address; asking again rarely changes that.
 */
export type PushState = 'fine' | 'retrying' | 'refused'

let state: PushState = 'fine'
const listeners = new Set<() => void>()

export const getPushState = () => state

export function onPushState(listener: () => void): () => void {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}

function setState(next: PushState) {
  if (next === state) return
  state = next
  for (const listener of listeners) listener()
}

/** What a browser says no to for good; anything else it throws may be over in a moment. */
const Refusals = ['NotAllowedError', 'NotSupportedError', 'SecurityError']

const isTemporary = (error: unknown) =>
  error instanceof PushProblem ? error.isTemporary : !(error instanceof DOMException && Refusals.includes(error.name))

let queue: Promise<void> = Promise.resolve()
let last: { wishes: PushWishes | null; owner: string | null } | null = null
let latest = 0
let failures = 0
let retryTimer: ReturnType<typeof setTimeout> | undefined

/**
 * Tells the server what this browser (or phone) wants to be notified about, subscribing it first if needed; null means
 * nothing. The call is repeated regularly, which also makes up for anything the server lost; as long as the server has
 * all of it in its database it isn't asked. Calls run one after another, but only the latest wish counts. One that
 * failed for a passing reason (offline, server restarting) is tried again a few times, less and less often.
 * @param owner Whose account is signed in: the notifications are the account's then, see {@link accountWishes}.
 */
export function syncPush(wishes: PushWishes | null, owner: string | null = null): Promise<void> {
  clearTimeout(retryTimer)
  last = { wishes, owner }
  const mine = ++latest
  queue = queue.then(async () => {
    if (mine !== latest) return
    try {
      await sync(wishes, owner)
      failures = 0
      setState('fine')
    } catch (error) {
      if (mine !== latest) return
      if (!isTemporary(error)) {
        failures = 0
        setState('refused')
        return
      }
      const wait = RetryAfterMs[failures++]
      // Once is nothing to bother anybody with.
      if (failures > 1) setState('retrying')
      if (wait === undefined) {
        failures = 0
        return
      }
      const asked = error instanceof PushProblem ? error.retryAfterMs ?? 0 : 0
      retryTimer = setTimeout(() => void syncPush(wishes, owner), Math.max(wait, asked))
    }
  })
  return queue
}

/** Somebody pressed "try again". */
export async function retryPush() {
  failures = 0
  if (last) await syncPush(last.wishes, last.owner)
}

/** For tests: as if the page had just been loaded. */
export function resetPush() {
  clearTimeout(retryTimer)
  last = null
  confirmed = null
  failures = 0
  setState('fine')
}
