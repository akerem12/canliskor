import { useEffect, useMemo, useRef, useState } from 'react'
import { politeWait } from '../dataSaver'
import { localizeNames } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import { describeError, isAbortError } from './http'

interface Polled<T> {
  key: string
  data: T | undefined
  error: string | null
}

/**
 * Loads something now and again every so often, as long as somebody is looking at the page. What was loaded last stays
 * until something newer is there, also when a load fails.
 * @param key Identifies what is being loaded; another one forgets the old result.
 * @param nextIn How many milliseconds until the next time, given what came; null for never.
 * @param changed Loads again at once when it is different from before, e.g. the score.
 */
export function usePolled<T>(key: string, load: (signal: AbortSignal) => Promise<T>, nextIn: (data: T | undefined) => number | null, changed = '') {
  const { language, t } = useI18n()
  const [state, setState] = useState<Polled<T>>({ key, data: undefined, error: null })
  const [attempt, setAttempt] = useState(0)
  const latest = useRef({ load, nextIn, t })
  useEffect(() => {
    latest.current = { load, nextIn, t }
  }, [load, nextIn, t])

  useEffect(() => {
    const controller = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined
    let isDue = false

    const run = () => {
      isDue = false
      latest.current.load(controller.signal).then(
        data => ({ data, error: null }),
        (e: unknown) => (isAbortError(e) ? null : { data: undefined, error: describeError(e, latest.current.t) }),
      ).then(result => {
        if (controller.signal.aborted || !result) return
        setState(current => {
          const before = current.key === key ? current.data : undefined
          return { key, data: result.error === null ? result.data : before, error: result.error }
        })
        const wait = latest.current.nextIn(result.data)
        if (wait === null) return
        timer = setTimeout(() => {
          if (document.hidden) isDue = true
          else run()
        }, politeWait(wait))
      })
    }
    // Nobody looks at a page in the background; back in front it catches up.
    const onVisible = () => {
      if (!document.hidden && isDue) run()
    }

    run()
    document.addEventListener('visibilitychange', onVisible)
    return () => {
      controller.abort()
      clearTimeout(timer)
      document.removeEventListener('visibilitychange', onVisible)
    }
  }, [key, changed, attempt])

  const current = state.key === key ? state : { data: undefined, error: null }
  const data = useMemo(() => (current.data ? localizeNames(current.data, language) : current.data), [current.data, language])
  return {
    data,
    error: current.data === undefined ? current.error : null,
    loading: current.data === undefined && current.error === null,
    retry: () => {
      setState({ key, data: undefined, error: null })
      setAttempt(n => n + 1)
    },
  }
}
