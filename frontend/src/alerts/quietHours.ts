// The hours in which this device gets no notifications. The server is told, as it is the one that sends them; an open
// page that shows its own (see useAlerts.ts) goes by them, too.

import { readDevice, writeDevice } from '../deviceStorage'
import { istanbulHour } from '../time'
import { useStored } from '../useStored'

export const QuietHoursKey = 'canliskor.quietHours.v1'

/** Whole hours in Istanbul, 0 to 23, like every time on the site. From 23 to 8 is across midnight; `to` is no longer quiet. */
export interface QuietHours {
  from: number
  to: number
}

/** Before anything was chosen: when European evenings are over. */
const suggested: QuietHours = { from: 1, to: 8 }

const isHour = (value: unknown): value is number => Number.isInteger(value) && (value as number) >= 0 && (value as number) <= 23

/** The hours stay known while they are switched off. */
export function parseQuietHours(stored: string | null): QuietHours & { isOn: boolean } {
  try {
    const { from, to, on } = JSON.parse(stored ?? '') as Record<string, unknown>
    if (isHour(from) && isHour(to) && from !== to) return { from, to, isOn: on === true }
  } catch {
    // Nothing chosen, or damaged.
  }
  return { ...suggested, isOn: false }
}

export const isQuietHour = ({ from, to }: QuietHours, hour: number) =>
  from < to ? hour >= from && hour < to : hour >= from || hour < to

/** Null if there are none. */
export function quietHoursOf(stored: string | null): QuietHours | null {
  const { from, to, isOn } = parseQuietHours(stored)
  return isOn ? { from, to } : null
}

export function isQuietNow(): boolean {
  const quiet = quietHoursOf(readDevice(QuietHoursKey))
  return quiet !== null && isQuietHour(quiet, istanbulHour())
}

export function useQuietHours() {
  const { from, to, isOn } = parseQuietHours(useStored(QuietHoursKey))
  const change = (next: Partial<QuietHours & { isOn: boolean }>) => {
    const chosen = { from, to, isOn, ...next }
    writeDevice(QuietHoursKey, JSON.stringify({ from: chosen.from, to: chosen.to, on: chosen.isOn }))
  }
  return { from, to, isOn, change }
}
