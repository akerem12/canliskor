import type { Dictionary } from '../i18n/en'
import { isNativeApp } from '../native/app'
import type { AlertPermission } from './useAlerts'

/** Why alerts can't be switched on, in words; null if they can. */
export function blockedReason(permission: AlertPermission, t: Dictionary): string | null {
  if (permission === 'unsupported') return t.alerts.unsupported
  if (permission === 'denied') return isNativeApp ? t.alerts.deniedApp : t.alerts.denied
  return null
}
