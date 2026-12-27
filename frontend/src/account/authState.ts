// Who is using the site, as far as the page knows.

import type { User } from './api'

export type AuthState =
  /** Not known yet. `failed`: the server was asked and couldn't say; it is asked again. */
  | { status: 'initializing'; failed: boolean }
  /** `notice`: the session ended without the visitor's doing, which the sign-in page says. */
  | { status: 'guest'; notice: 'sessionEnded' | null }
  | { status: 'authenticated'; user: User }
  /** Signed in, and what was on this device is being carried over into the account. */
  | { status: 'importing'; user: User }

export type AuthAction =
  | { type: 'answered'; user: User | null }
  | { type: 'unanswered' }
  | { type: 'signedIn'; user: User }
  | { type: 'signedOut' }
  | { type: 'sessionEnded' }
  | { type: 'importStarted' }
  | { type: 'importFinished' }

export const initialAuthState: AuthState = { status: 'initializing', failed: false }

/** The account that is signed in; null for a guest and as long as it isn't known. */
export const userOf = (state: AuthState): User | null =>
  state.status === 'authenticated' || state.status === 'importing' ? state.user : null

export function authReducer(state: AuthState, action: AuthAction): AuthState {
  switch (action.type) {
    case 'answered':
      if (action.user === null) {
        // Somebody who was signed in a moment ago is told; a guest just stays one.
        return userOf(state) ? { status: 'guest', notice: 'sessionEnded' } : state.status === 'guest' ? state : { status: 'guest', notice: null }
      }
      // The same person: whatever is under way, such as a transfer, goes on.
      return userOf(state)?.key === action.user.key ? state : { status: 'authenticated', user: action.user }

    case 'unanswered':
      // No answer is no reason to sign anybody out, nor to take somebody for a guest.
      return state.status === 'initializing' ? { status: 'initializing', failed: true } : state

    case 'signedIn':
      return { status: 'authenticated', user: action.user }

    case 'signedOut':
      return { status: 'guest', notice: null }

    case 'sessionEnded':
      return userOf(state) ? { status: 'guest', notice: 'sessionEnded' } : state

    case 'importStarted':
      return state.status === 'authenticated' ? { status: 'importing', user: state.user } : state

    case 'importFinished':
      return state.status === 'importing' ? { status: 'authenticated', user: state.user } : state
  }
}
