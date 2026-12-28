// Notifications in the Android app. The website uses the browser's Notification API and a service worker; the
// app's web view has neither, so here the same jobs go through Capacitor's plugins: Firebase delivers what the
// server sends (also while the app is closed), and the phone's own notifications show what the open app notices.

import { LocalNotifications } from '@capacitor/local-notifications'
import type { PushNotificationSchema } from '@capacitor/push-notifications'
import { PushNotifications } from '@capacitor/push-notifications'
import { remember } from '../alerts/history'
import { isNativeApp, onAppActiveChange } from './app'

/** The channel all match notifications use; the backend names the same one (FcmPushSender.AndroidChannelId). */
const ChannelId = 'matches'

/** The white-on-transparent icon in android/app/src/main/res/drawable. */
const SmallIcon = 'ic_stat_notify'

/** What the app's notifications say and where a tap leads: a page of this app, e.g. "/?league=tur.1&match=1". */
export interface NativeNotification {
  title: string
  body: string
  /** The same tag replaces the earlier notification instead of adding a second one. */
  tag: string
  url: string
}

/** Android wants a number where the web has a tag; the same tag always gives the same number. */
export function notificationId(tag: string): number {
  let hash = 0
  for (let i = 0; i < tag.length; i++) hash = (Math.imul(hash, 31) + tag.charCodeAt(i)) | 0
  return Math.abs(hash)
}

/**
 * Opens a page of the app the way a link would: the address changes and the app's router is told, so the open
 * tab ("&tab=lineups") comes along. Anything that isn't a page of this app is ignored.
 */
export function openAppUrl(url: unknown) {
  if (typeof url !== 'string' || !url.startsWith('/') || url.startsWith('//')) return
  window.history.pushState(null, '', url)
  window.dispatchEvent(new PopStateEvent('popstate'))
}

/** "default": not asked yet. */
export async function nativePermission(): Promise<NotificationPermission> {
  const { receive } = await PushNotifications.checkPermissions()
  return receive === 'granted' || receive === 'denied' ? receive : 'default'
}

/** Shows Android's permission question (Android 13 and later; earlier versions simply allow). */
export async function requestNativePermission(): Promise<NotificationPermission> {
  const { receive } = await PushNotifications.requestPermissions()
  return receive === 'granted' ? 'granted' : 'denied'
}

/** Shows a notification from the app itself. */
export function showNative(notification: NativeNotification) {
  void LocalNotifications.schedule({
    notifications: [{
      id: notificationId(notification.tag),
      title: notification.title,
      body: notification.body,
      channelId: ChannelId,
      smallIcon: SmallIcon,
      // Shown at once, so no alarm is involved. Left at its default (exact), the plugin sends the user to
      // Android's "Alarms & reminders" settings screen first.
      isExactNotification: false,
      extra: { url: notification.url },
    }],
  })
}

const RegistrationTimeoutMs = 15_000

/** How long the server's silent message may take to get here. Usually it is a second or two. */
const ClaimTimeoutMs = 20_000

/** What the server sends the phone, to be sure the phone really has the token it was told (backend FcmPushSender). */
export interface PushClaim {
  id: string
  secret: string
}

let claimWaiter: ((claim: PushClaim) => void) | null = null

/** @returns The claim in a message's data; null if it is any other message. */
export function readPushClaim(data: unknown): PushClaim | null {
  if (typeof data !== 'object' || data === null) return null
  const { subscriptionId, subscriptionSecret } = data as Record<string, unknown>
  return typeof subscriptionId === 'string' && typeof subscriptionSecret === 'string'
    ? { id: subscriptionId, secret: subscriptionSecret }
    : null
}

/**
 * Waits for the server's silent message. Call it before asking for the message, so it can't be missed, and cancel()
 * when done either way.
 * @returns `received` gives the claim, or null if none came in time.
 */
export function awaitPushClaim(): { received: Promise<PushClaim | null>; cancel: () => void } {
  let settle: (claim: PushClaim | null) => void = () => {}
  const received = new Promise<PushClaim | null>(resolve => {
    settle = resolve
  })
  const finish = (claim: PushClaim | null) => {
    clearTimeout(timer)
    if (claimWaiter === finish) claimWaiter = null
    settle(claim)
  }
  const timer = setTimeout(() => finish(null), ClaimTimeoutMs)
  claimWaiter = finish
  return { received, cancel: () => finish(null) }
}

const textOf = (value: unknown) => (typeof value === 'string' && value.length > 0 ? value : null)

/** Notes down a notification of the server's for the list of past ones, as much as the phone says about it. */
function rememberPush(notification: PushNotificationSchema) {
  const data = (notification.data ?? {}) as Record<string, unknown>
  const title = textOf(data.title) ?? textOf(notification.title)
  const key = textOf(data.tag) ?? textOf(notification.tag)
  if (title && key) void remember({ key, title, body: textOf(data.body) ?? textOf(notification.body) ?? '', url: textOf(data.url) })
}

/** While the app is closed the phone shows notifications without telling it. What is still among them can be asked for. */
const rememberDelivered = () => PushNotifications.getDeliveredNotifications().then(
  ({ notifications }) => {
    for (const notification of notifications) rememberPush(notification)
  },
  () => {},
)

let waiting: { resolve: (token: string) => void; reject: (error: Error) => void }[] = []
let listening: Promise<unknown> | null = null
let channelName = 'Matches'

/**
 * Everything the app listens for, set up once: the token Firebase gives this phone, taps on notifications, and
 * notifications arriving while the app is open (Android only shows those by itself when the app isn't).
 */
function listen() {
  if (!listening) {
    listening = Promise.all([
      // Importance 4: pops up and makes a sound. The user can change that per channel in the phone's settings.
      PushNotifications.createChannel({ id: ChannelId, name: channelName, importance: 4, visibility: 1 }),
      PushNotifications.addListener('registration', token => {
        const pending = waiting
        waiting = []
        for (const { resolve } of pending) resolve(token.value)
      }),
      PushNotifications.addListener('registrationError', error => {
        const pending = waiting
        waiting = []
        for (const { reject } of pending) reject(new Error(error.error))
      }),
      PushNotifications.addListener('pushNotificationActionPerformed', action => {
        rememberPush(action.notification)
        openAppUrl(action.notification.data?.url)
      }),
      LocalNotifications.addListener('localNotificationActionPerformed', action => openAppUrl(action.notification.extra?.url)),
      PushNotifications.addListener('pushNotificationReceived', notification => {
        // Between the server and the app: nothing to show, whether anyone still waits for it or not.
        const claim = readPushClaim(notification.data)
        if (claim) {
          claimWaiter?.(claim)
          return
        }

        const { title, body, tag, url } = notification.data ?? {}
        if (typeof title === 'string' && typeof tag === 'string') {
          showNative({ title, body: typeof body === 'string' ? body : '', tag, url: typeof url === 'string' ? url : '/' })
          rememberPush(notification)
        }
      }),
    ]).catch(err => {
      // Allow a later attempt if startup failed once.
      listening = null
      throw err
    })
  }
  return listening
}

let isLookingBack = false

/**
 * Starts listening for taps on notifications. Called when the app starts, so a tap that opened the app is
 * handled even if alerts were never touched in this run.
 * @param name The channel's name in the phone's notification settings, in the app's language.
 */
export function startNativeNotifications(name: string) {
  if (!isNativeApp) return
  const changed = name !== channelName
  channelName = name
  if (listening && changed) {
    void PushNotifications.createChannel({ id: ChannelId, name: channelName, importance: 4, visibility: 1 }).catch(() => {})
  }
  void listen().catch(() => {})
  if (isLookingBack) return
  isLookingBack = true
  void rememberDelivered()
  onAppActiveChange(active => {
    if (active) void rememberDelivered()
  })
}

/**
 * Registers this phone with Firebase. Permission must have been granted.
 * @returns The token the server sends this phone's notifications to. It can change (rarely), so ask every time.
 */
export async function nativePushToken(): Promise<string> {
  await listen()
  return new Promise<string>((resolve, reject) => {
    const settle = (fn: () => void) => {
      clearTimeout(timer)
      waiting = waiting.filter(entry => entry !== waiter)
      fn()
    }
    const waiter = {
      resolve: (token: string) => settle(() => resolve(token)),
      reject: (error: Error) => settle(() => reject(error)),
    }
    // Never let a silent Firebase registration stall the serial push queue forever.
    const timer = setTimeout(() => waiter.reject(new Error('Firebase registration timed out')), RegistrationTimeoutMs)
    waiting.push(waiter)
    PushNotifications.register().catch(err => waiter.reject(err instanceof Error ? err : new Error(String(err))))
  })
}

/** Gives the phone's Firebase token back: nothing sent to it arrives any more. nativePushToken() gets a new one. */
export async function dropNativePushToken(): Promise<void> {
  await PushNotifications.unregister()
}
