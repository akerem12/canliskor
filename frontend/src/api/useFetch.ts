import { useEffect, useMemo, useRef, useState } from 'react'
import { isSavingData } from '../dataSaver'
import { ExpiringCache } from '../expiringCache'
import { localizeNames } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import { describeError, isAbortError } from './http'

interface FetchState<T> {
  key: string
  data: T | null
  error: string | null
}

/** Football and Formula 1 only, the same for every visitor: nothing in here belongs to an account. */
const responseCache = new ExpiringCache<unknown>(100, 5 * 60_000)

/** A request on its way, for everybody who asked for the same thing meanwhile. */
interface SharedLoad<T = unknown> {
  promise: Promise<T>
  controller: AbortController
  waiting: number
}

const inFlight = new Map<string, SharedLoad>()

const readCache = <T>(key: string) => (responseCache.get(key) ?? null) as T | null

/** Joins the request that is on its way for this key, or makes it. Whoever leaves calls {@link leave}. */
export function join<T>(key: string, load: (signal: AbortSignal) => Promise<T>): SharedLoad<T> {
  const existing = inFlight.get(key)
  if (existing) {
    existing.waiting++
    return existing as SharedLoad<T>
  }

  const controller = new AbortController()
  const promise = load(controller.signal).then(
    data => {
      responseCache.set(key, data)
      return data
    },
  ).finally(() => {
    if (inFlight.get(key) === shared) inFlight.delete(key)
  })
  const shared = { promise, controller, waiting: 1 }
  inFlight.set(key, shared)
  return shared
}

/** Nobody left who waits for it: the request is given up. Not at once, as the next page may want the same thing. */
export function leave(key: string, shared: SharedLoad) {
  shared.waiting--
  setTimeout(() => {
    if (shared.waiting > 0 || inFlight.get(key) !== shared) return
    inFlight.delete(key)
    shared.controller.abort()
  }, 0)
}

/** Starts loading a key in the background so opening its tab renders immediately without a duplicate request. Not while saving data. */
export function prefetch<T>(key: string, load: (signal: AbortSignal) => Promise<T>): void {
  if (isSavingData()) return
  if (readCache<T>(key) !== null || inFlight.has(key)) return
  join(key, load).promise.catch(() => {})
}

/** Clears the client fetch cache and in-flight map (for unit tests). */
export function clearFetchCache(): void {
  responseCache.clear()
  inFlight.clear()
}

/**
 * Loads something once per key (with a short in-memory cache and shared in-flight deduplication)
 * and tells apart "still loading", "failed" and "here it is".
 * Team, competition and country names in the result are in the site's language.
 * @param key Identifies what is being loaded; a new key starts a new load and forgets the old result.
 */
export function useFetch<T>(key: string, load: (signal?: AbortSignal) => Promise<T>) {
  const { language, t } = useI18n()
  const [state, setState] = useState<FetchState<T>>(() => {
    const cached = readCache<T>(key)
    return { key, data: cached, error: null }
  })
  const [attempt, setAttempt] = useState(0)

  // The loader is recreated on every render; only a new key (or a retry) should trigger a load.
  const loadRef = useRef(load)
  const tRef = useRef(t)
  useEffect(() => {
    loadRef.current = load
    tRef.current = t
  }, [load, t])

  useEffect(() => {
    // Cached entries are returned synchronously during render below; nothing to synchronize.
    if (readCache<T>(key) !== null) return

    let cancelled = false
    const shared = join(key, signal => loadRef.current(signal))
    shared.promise.then(
      data => {
        if (!cancelled) setState({ key, data, error: null })
      },
      (e: unknown) => {
        if (!cancelled && !isAbortError(e)) {
          setState({ key, data: null, error: describeError(e, tRef.current) })
        }
      },
    )
    return () => {
      cancelled = true
      leave(key, shared)
    }
  }, [key, attempt])

  // Check cache synchronously on key switch so prefetched tabs never flash a loading skeleton.
  const cachedNow = readCache<T>(key)
  const current = state.key === key
    ? (state.data !== null ? state : cachedNow !== null ? { data: cachedNow, error: null } : state)
    : { data: cachedNow, error: null }
  const data = useMemo(() => localizeNames(current.data, language), [current.data, language])
  return {
    data,
    error: current.error,
    loading: current.data === null && current.error === null,
    retry: () => {
      responseCache.delete(key)
      setState({ key, data: null, error: null })
      setAttempt(n => n + 1)
    },
  }
}
