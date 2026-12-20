import { useEffect, useMemo, useRef, useState } from 'react'
import { localizeNames } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import { describeError, isAbortError } from './http'

interface FetchState<T> {
  key: string
  data: T | null
  error: string | null
}

interface CacheEntry {
  data: unknown
  expiresAt: number
}

const CacheTtlMs = 5 * 60_000
const MaxCacheEntries = 100

const responseCache = new Map<string, CacheEntry>()
const inFlight = new Map<string, Promise<unknown>>()

function readCache<T>(key: string): T | null {
  const entry = responseCache.get(key)
  if (!entry) return null
  if (Date.now() >= entry.expiresAt) {
    responseCache.delete(key)
    return null
  }
  return entry.data as T
}

function writeCache(key: string, data: unknown): void {
  if (responseCache.has(key)) responseCache.delete(key)
  else if (responseCache.size >= MaxCacheEntries) {
    const oldest = responseCache.keys().next().value
    if (oldest !== undefined) responseCache.delete(oldest)
  }
  responseCache.set(key, { data, expiresAt: Date.now() + CacheTtlMs })
}

function startSharedLoad<T>(key: string, load: () => Promise<T>): Promise<T> {
  const existing = inFlight.get(key)
  if (existing) return existing as Promise<T>

  const promise = load().then(
    data => {
      writeCache(key, data)
      return data
    },
  ).finally(() => {
    inFlight.delete(key)
  })
  inFlight.set(key, promise)
  return promise
}

/** Starts loading a key in the background so opening its tab renders immediately without a duplicate request. */
export function prefetch<T>(key: string, load: () => Promise<T>): void {
  if (readCache(key) !== null || inFlight.has(key)) return
  startSharedLoad(key, load).catch(() => {})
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
    startSharedLoad(key, () => loadRef.current()).then(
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
