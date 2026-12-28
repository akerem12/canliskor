// Matches the visitor keeps at the top of their day's list, whoever plays. Kept on this device.

import { useMemo } from 'react'
import type { Match } from './api/types'
import { readDevice, writeDevice } from './deviceStorage'
import { useStored } from './useStored'

export const PinsKey = 'canliskor.pinned.v1'

type Pin = Pick<Match, 'id' | 'leagueCode' | 'kickoff'>

/** By then a match is over, extra time included, and its day is no longer the one that is opened. */
const ForgetAfterMs = 24 * 60 * 60_000
const MaxPins = 50

const isText = (value: unknown): value is string => typeof value === 'string' && value.length > 0

/** Whether there is any use in pinning it. */
export const canPin = ({ kickoff }: Pick<Match, 'kickoff'>, now = Date.now()) => now - Date.parse(kickoff) < ForgetAfterMs

/** Anything damaged is dropped, and so is what is long over. */
export function parsePins(stored: string | null, now: number): Pin[] {
  if (stored === null) return []
  try {
    const raw: unknown = JSON.parse(stored)
    return (Array.isArray(raw) ? raw : [])
      .filter((pin): pin is Pin => isText(pin?.id) && isText(pin?.leagueCode) && isText(pin?.kickoff))
      .filter(pin => canPin(pin, now))
  } catch {
    return []
  }
}

/** Full, the one pinned first makes room. */
export function togglePin(pins: Pin[], { id, leagueCode, kickoff }: Pin): Pin[] {
  return pins.some(pin => pin.id === id)
    ? pins.filter(pin => pin.id !== id)
    : [...pins, { id, leagueCode, kickoff }].slice(-MaxPins)
}

/** As stored on this device, without those that are long over. */
const pinsFrom = (stored: string | null) => parsePins(stored, Date.now())

export function usePins() {
  const stored = useStored(PinsKey)
  const ids = useMemo(() => new Set(pinsFrom(stored).map(pin => pin.id)), [stored])
  /** What is stored now is changed, not what this tab showed: another tab may have been faster. */
  const toggle = (match: Match) => writeDevice(PinsKey, JSON.stringify(togglePin(pinsFrom(readDevice(PinsKey)), match)))
  return { ids, toggle }
}
