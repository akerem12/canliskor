import type { ReactNode } from 'react'
import { useCallback, useEffect, useMemo, useReducer, useRef, useState } from 'react'
import { onAppActiveChange } from '../native/app'
import type { User } from './api'
import { getSession, listenForSignOut } from './api'
import { authReducer, initialAuthState, userOf } from './authState'
import type { Auth } from './useAuth'
import { AuthContext } from './useAuth'

/** How long to wait before asking again when the server couldn't say; the last one repeats. */
const RetryAfterMs = [3_000, 10_000, 30_000, 120_000]

/** Coming back to the page after this long, whoever is signed in is checked again: it may have been ended elsewhere. */
const StaleAfterMs = 10 * 60_000

/** Tells the site's other tabs, so none goes on showing an account that was signed out here. */
const ChannelName = 'canliskor.account'

interface Server {
  accounts: boolean
  registration: boolean
  contactEmail: string | null
}

/**
 * Knows who is signed in. Until the server has said so, nobody is taken for a guest: that would show the wrong things
 * for a moment and, later, overwrite somebody's own data with a guest's.
 */
export function AuthProvider({ children }: { children: ReactNode }) {
  const [state, dispatch] = useReducer(authReducer, initialAuthState)
  const [server, setServer] = useState<Server>({ accounts: true, registration: true, contactEmail: null })
  const checkedAt = useRef(0)
  const failures = useRef(0)
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const channel = useRef<BroadcastChannel | null>(null)
  /** Counts what the visitor did, so an answer that was under way meanwhile is not taken for news. */
  const turn = useRef(0)

  const stopAsking = useCallback(() => {
    if (timer.current) clearTimeout(timer.current)
    timer.current = null
  }, [])

  const check = useCallback(function ask() {
    stopAsking()
    const asked = turn.current
    getSession().then(
      ({ user, ...rest }) => {
        if (asked !== turn.current) return
        failures.current = 0
        checkedAt.current = Date.now()
        setServer(rest)
        dispatch({ type: 'answered', user })
      },
      () => {
        if (asked !== turn.current) return
        dispatch({ type: 'unanswered' })
        timer.current = setTimeout(ask, RetryAfterMs[Math.min(failures.current++, RetryAfterMs.length - 1)])
      },
    )
  }, [stopAsking])

  useEffect(() => {
    check()
    return stopAsking
  }, [check, stopAsking])

  useEffect(() => listenForSignOut(() => {
    turn.current++
    dispatch({ type: 'sessionEnded' })
  }), [])

  useEffect(() => {
    if (typeof BroadcastChannel === 'undefined') return
    const tabs = new BroadcastChannel(ChannelName)
    tabs.onmessage = check
    channel.current = tabs
    return () => {
      channel.current = null
      tabs.close()
    }
  }, [check])

  // A guest is not asked about again: only this device can change that. Whoever is signed in is, after a while.
  const isSignedIn = userOf(state) !== null
  useEffect(() => {
    if (!isSignedIn) return
    const onReturn = () => {
      if (document.visibilityState === 'visible' && Date.now() - checkedAt.current > StaleAfterMs) check()
    }
    document.addEventListener('visibilitychange', onReturn)
    const stop = onAppActiveChange(active => {
      if (active) onReturn()
    })
    return () => {
      document.removeEventListener('visibilitychange', onReturn)
      stop()
    }
  }, [isSignedIn, check])

  const signedIn = useCallback((user: User) => {
    turn.current++
    checkedAt.current = Date.now()
    dispatch({ type: 'signedIn', user })
    channel.current?.postMessage('changed')
  }, [])

  const signedOut = useCallback(() => {
    turn.current++
    dispatch({ type: 'signedOut' })
    channel.current?.postMessage('changed')
  }, [])

  const importing = useCallback((running: boolean) => dispatch({ type: running ? 'importStarted' : 'importFinished' }), [])

  const value = useMemo<Auth>(() => ({
    state,
    available: server.accounts,
    canRegister: server.registration,
    contactEmail: server.contactEmail,
    signedIn,
    signedOut,
    importing,
    check,
  }), [state, server, signedIn, signedOut, importing, check])

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}
