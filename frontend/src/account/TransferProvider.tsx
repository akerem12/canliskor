import type { ReactNode } from 'react'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { AlertsStorageKey } from '../alerts/alerts'
import { StorageKey as FavoritesStorageKey } from '../favorites/favorites'
import { useStored } from '../useStored'
import { AccountError } from './api'
import type { TransferOutcome } from './carryOver'
import { carryOverAlone, declineTransfer, findNow } from './carryOver'
import { entriesOf, isAnything, parseNotes, TransferStorageKey } from './transfer'
import { useAccountData } from './useAccountData'
import { useAuth } from './useAuth'
import type { Transfer } from './useTransfer'
import { TransferContext } from './useTransfer'

/** How the last try ended, and for whom: nobody else gets to see it. */
interface Ended {
  owner: string
  outcome: TransferOutcome | null
  problem: string | null
}

/** Keeps the one transfer there can be, for the pages that ask about it. */
export function TransferProvider({ children }: { children: ReactNode }) {
  const { importing } = useAuth()
  const { owner, data, refresh } = useAccountData()
  const favorites = useStored(FavoritesStorageKey)
  const alerts = useStored(AlertsStorageKey)
  const storedNotes = useStored(TransferStorageKey)
  const [ended, setEnded] = useState<Ended | null>(null)
  const [runningFor, setRunningFor] = useState<string | null>(null)
  const [putOffBy, setPutOffBy] = useState<string | null>(null)
  const busy = useRef(false)

  const start = useCallback(() => {
    if (owner === null || busy.current) return
    busy.current = true
    setRunningFor(owner)
    setEnded(null)
    importing(true)
    void carryOverAlone(owner)
      .then(
        outcome => setEnded({ owner, outcome, problem: null }),
        (error: unknown) => setEnded({ owner, outcome: null, problem: error instanceof AccountError ? error.code : 'unexpected' }),
      )
      .then(refresh)
      .finally(() => {
        busy.current = false
        setRunningFor(null)
        importing(false)
      })
  }, [owner, importing, refresh])

  // Agreed to on an earlier visit, and the answer never came: that is finished without asking again, once per visit.
  const resumed = useRef<string | null>(null)
  const unfinished = owner !== null && owner in parseNotes(storedNotes).agreed
  const isLoaded = data !== null
  useEffect(() => {
    if (!unfinished || !isLoaded || resumed.current === owner) return
    resumed.current = owner
    start()
  }, [unfinished, isLoaded, owner, start])

  const value = useMemo<Transfer>(() => {
    // The two texts stand for what is on the device; the rest of it is no reason to look again.
    const all = owner === null || !isLoaded || (favorites ?? alerts) === null ? null : findNow()
    const found = all && isAnything(all) ? all : null
    const answered = owner === null ? [] : parseNotes(storedNotes).answered[owner] ?? []
    const own = ended?.owner === owner ? ended : null
    return {
      found,
      asking: found !== null && putOffBy !== owner && entriesOf(found).some(entry => !answered.includes(entry)),
      running: runningFor !== null && runningFor === owner,
      unfinished,
      problem: own?.problem ?? null,
      outcome: own?.outcome ?? null,
      start,
      later: () => setPutOffBy(owner),
      decline: () => {
        if (owner !== null) declineTransfer(owner)
      },
      close: () => setEnded(null),
    }
  }, [owner, isLoaded, favorites, alerts, storedNotes, ended, putOffBy, runningFor, unfinished, start])

  return <TransferContext.Provider value={value}>{children}</TransferContext.Provider>
}
