import type { ReactNode } from 'react'
import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react'
import { clearHistory } from '../alerts/history'
import { clearFavoriteFeeds } from '../favorites/feedCache'
import { getLiveConnection, onAccountChange, onLiveConnection } from '../live/liveConnection'
import { onAppActiveChange } from '../native/app'
import { useStored } from '../useStored'
import { HintStorageKey, parseHint, writeHint } from './accountHint'
import { accountServer } from './accountServer'
import { AccountStore, emptySnapshot } from './accountStore'
import { followAccount } from './api'
import { userOf } from './authState'
import type { AccountDataValue } from './useAccountData'
import { AccountDataContext, guestData } from './useAccountData'
import { useAuth } from './useAuth'

/** After it couldn't be loaded; the last one repeats. */
const RetryAfterMs = [3_000, 10_000, 30_000, 120_000]

/** Back on the page after this long, whatever changed elsewhere meanwhile may have been missed. */
const StaleAfterMs = 60_000

/** The page hears of changes from the moment its connection stands. Loaded this short before, it isn't loaded again. */
const JustLoadedMs = 10_000

/** Several changes made elsewhere in a row are fetched once. */
const SettleMs = 300

const noStore = { subscribe: () => () => {}, getSnapshot: () => emptySnapshot }

/**
 * Has the signed-in account's favourites, matches and preferences for the whole site. They come from the server and stay
 * in memory: nothing of them is written to this device but what the next page load should look like (accountHint.ts).
 */
export function AccountDataProvider({ children }: { children: ReactNode }) {
  const { state, check } = useAuth()
  const owner = userOf(state)?.key ?? null
  const isGuest = state.status === 'guest'
  const storedHint = useStored(HintStorageKey)
  const hint = useMemo(() => parseHint(storedHint), [storedHint])
  /** Something was clicked before it was known whose it would be. */
  const [tooEarly, setTooEarly] = useState(false)

  // Another account is another store: nothing of the one before can be left in it.
  const store = useMemo(() => (owner === null ? null : new AccountStore(accountServer)), [owner])
  const { subscribe, getSnapshot } = store ?? noStore
  const { data, failed, problem } = useSyncExternalStore(subscribe, getSnapshot, getSnapshot)

  useEffect(() => {
    if (!store) return
    store.open()
    return () => {
      store.close()
      clearFavoriteFeeds()
    }
  }, [store])

  // What an account was notified about tells whom it follows: gone from this device once somebody signs out.
  const lastOwner = useRef(owner)
  useEffect(() => {
    if (lastOwner.current !== null && lastOwner.current !== owner && state.status !== 'initializing') void clearHistory()
    if (state.status !== 'initializing') lastOwner.current = owner
  }, [owner, state.status])

  const { language = null, theme = null } = data?.preferences ?? hint ?? {}
  useEffect(() => {
    if (isGuest) writeHint(null)
    else if (owner !== null) writeHint({ language, theme })
  }, [isGuest, owner, language, theme])

  useEffect(() => {
    if (!store || !failed) return
    let [attempt, stopped] = [0, false]
    let timer: ReturnType<typeof setTimeout>
    const again = () => {
      if (stopped) return
      timer = setTimeout(() => void store.refresh().then(again), RetryAfterMs[Math.min(attempt++, RetryAfterMs.length - 1)])
    }
    again()
    return () => {
      stopped = true
      clearTimeout(timer)
    }
  }, [store, failed])

  useEffect(() => {
    if (!store) return
    const onReturn = () => {
      if (document.visibilityState === 'visible') store.refreshIfOlderThan(StaleAfterMs)
    }
    document.addEventListener('visibilitychange', onReturn)
    window.addEventListener('online', onReturn)
    const stop = onAppActiveChange(active => {
      if (active) onReturn()
    })
    return () => {
      document.removeEventListener('visibilitychange', onReturn)
      window.removeEventListener('online', onReturn)
      stop()
    }
  }, [store])

  useEffect(() => {
    if (!store) return
    let timer: ReturnType<typeof setTimeout>
    const stop = onAccountChange(() => {
      clearTimeout(timer)
      timer = setTimeout(() => void store.refresh(), SettleMs)
    })
    return () => {
      stop()
      clearTimeout(timer)
    }
  }, [store])

  const connection = useSyncExternalStore(onLiveConnection, getLiveConnection, getLiveConnection)
  useEffect(() => {
    if (!store || connection === null) return
    // Whatever goes wrong here is made up for by the next connection or by coming back to the page.
    followAccount(connection).then(() => store.refreshIfOlderThan(JustLoadedMs), () => {})
  }, [store, connection])

  const mode = owner !== null ? 'account' : hint && !isGuest ? 'waiting' : 'guest'
  const change = useCallback<AccountDataValue['change']>(wanted => {
    if (store) void store.change(wanted)
    else setTooEarly(true)
  }, [store])

  const value = useMemo<AccountDataValue>(() => {
    if (mode === 'guest') return { ...guestData, settled: isGuest }
    return {
      mode,
      settled: mode === 'account',
      owner,
      data,
      failed: failed || (state.status === 'initializing' && state.failed),
      problem: problem ?? (tooEarly && mode === 'waiting' ? 'unavailable' : null),
      language, theme,
      showOdds: data?.preferences.showOdds ?? null,
      change,
      dismissProblem: () => {
        store?.dismissProblem()
        setTooEarly(false)
      },
      refresh: async () => {
        if (store) await store.refresh()
        else check()
      },
      saved: async () => store?.settled(),
    }
  }, [mode, isGuest, owner, data, failed, state, problem, tooEarly, language, theme, change, store, check])

  return <AccountDataContext.Provider value={value}>{children}</AccountDataContext.Provider>
}
