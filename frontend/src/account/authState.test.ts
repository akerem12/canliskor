import { describe, expect, it } from 'vitest'
import type { AuthAction, AuthState } from './authState'
import { authReducer, initialAuthState, userOf } from './authState'

const ada = { key: 'a', email: 'ada@example.org', createdAt: '2026-12-26T10:00:00Z' }
const bob = { key: 'b', email: 'bob@example.org', createdAt: '2026-12-26T10:00:00Z' }
const after = (...actions: AuthAction[]) => actions.reduce(authReducer, initialAuthState)

describe('who is signed in', () => {
  it('takes nobody for a guest before the server has said so', () => {
    expect(initialAuthState.status).toBe('initializing')
    expect(after({ type: 'unanswered' })).toEqual({ status: 'initializing', failed: true })
    expect(after({ type: 'unanswered' }, { type: 'answered', user: null })).toEqual({ status: 'guest', notice: null })
    expect(after({ type: 'unanswered' }, { type: 'answered', user: ada })).toEqual({ status: 'authenticated', user: ada })
  })

  it('signs nobody out because the server is away', () => {
    expect(after({ type: 'signedIn', user: ada }, { type: 'unanswered' })).toEqual({ status: 'authenticated', user: ada })
    expect(after({ type: 'answered', user: null }, { type: 'unanswered' }).status).toBe('guest')
  })

  it('tells a session that ended from somebody signing out', () => {
    expect(after({ type: 'signedIn', user: ada }, { type: 'signedOut' })).toEqual({ status: 'guest', notice: null })
    expect(after({ type: 'signedIn', user: ada }, { type: 'sessionEnded' })).toEqual({ status: 'guest', notice: 'sessionEnded' })
    expect(after({ type: 'signedIn', user: ada }, { type: 'answered', user: null })).toEqual({ status: 'guest', notice: 'sessionEnded' })
    // Asked again, the notice stays until somebody signs in; a guest has no session that could end.
    expect(after({ type: 'signedIn', user: ada }, { type: 'sessionEnded' }, { type: 'answered', user: null })).toMatchObject({ notice: 'sessionEnded' })
    expect(after({ type: 'answered', user: null }, { type: 'sessionEnded' })).toEqual({ status: 'guest', notice: null })
  })

  it('leaves nothing of the one before when somebody else signs in', () => {
    expect(userOf(after({ type: 'signedIn', user: ada }, { type: 'answered', user: bob }))).toEqual(bob)
    expect(after({ type: 'signedIn', user: ada }, { type: 'importStarted' }, { type: 'answered', user: bob })).toEqual({ status: 'authenticated', user: bob })
  })

  it('is importing only while somebody is signed in, and the same account goes on with it', () => {
    const importing: AuthState = { status: 'importing', user: ada }
    expect(after({ type: 'answered', user: null }, { type: 'importStarted' }).status).toBe('guest')
    expect(after({ type: 'signedIn', user: ada }, { type: 'importStarted' })).toEqual(importing)
    expect(authReducer(importing, { type: 'answered', user: { ...ada } })).toBe(importing)
    expect(authReducer(importing, { type: 'importFinished' })).toEqual({ status: 'authenticated', user: ada })
    expect(authReducer(importing, { type: 'signedOut' }).status).toBe('guest')
  })
})
