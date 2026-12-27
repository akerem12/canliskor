import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { AccountChange, AccountPreferences, Bootstrap } from './accountData'
import { AccountStore } from './accountStore'
import { AccountError } from './api'

const gs = { teamId: '432', leagueCode: 'tur.1', name: 'Galatasaray', logoUrl: null }
const fb = { teamId: '436', leagueCode: 'tur.1', name: 'Fenerbahce', logoUrl: null }
const star = (team: typeof gs, on = true): AccountChange => ({ kind: 'team', team, on })
const match = { id: '7', leagueCode: 'tur.1', kickoff: '2026-10-09T20:00:00Z' }

/** The server, with what one account has. A request waits until the test lets it through. */
function fakeServer(account: Partial<{ teams: (typeof gs)[]; preferences: AccountPreferences }> = {}) {
  const own = { teams: [] as (typeof gs)[], preferences: { language: null, theme: null, showOdds: null, version: 0 } as AccountPreferences, ...account }
  const asked: string[] = []
  const failures: (string | null)[] = []
  let gate: Promise<void> = Promise.resolve()
  const step = async (what: string) => {
    asked.push(what)
    await gate
    const failure = failures.shift()
    if (failure) throw new AccountError(failure, 503)
  }
  return {
    own, asked, failures,
    /** Holds every request from now on; the returned function lets them go. */
    hold: () => {
      let release = () => {}
      gate = new Promise(resolve => { release = resolve })
      return release
    },
    load: async (): Promise<Bootstrap> => {
      await step('load')
      return { user: { key: 'a' }, preferences: { ...own.preferences }, favorites: { teams: [...own.teams], leagues: [] }, matches: [] }
    },
    apply: async (change: AccountChange, version: number) => {
      await step(change.kind === 'team' ? `${change.on ? '+' : '-'}${change.team.teamId}` : change.kind)
      if (change.kind === 'team') {
        own.teams = own.teams.filter(team => team.teamId !== change.team.teamId)
        if (change.on) own.teams.push(change.team as typeof gs)
      }
      if (change.kind !== 'preferences') return null
      if (version !== own.preferences.version) throw new AccountError('changed_elsewhere', 409)
      own.preferences = { ...own.preferences, ...change.set, version: version + 1 }
      return { ...own.preferences }
    },
  }
}

describe('the account on the page', () => {
  let server: ReturnType<typeof fakeServer>
  let store: AccountStore
  const teams = () => store.getSnapshot().data?.favorites.teams.map(team => team.teamId)
  const opened = async (account?: Parameters<typeof fakeServer>[0]) => {
    server = fakeServer(account)
    store = new AccountStore(server)
    store.open()
    await store.settled()
  }
  beforeEach(() => opened({ teams: [gs] }))

  it('shows a change at once and keeps it when the server has it', async () => {
    const release = server.hold()
    void store.change(star(fb))
    expect(teams()).toEqual(['432', '436'])
    release()
    await store.settled()

    expect(teams()).toEqual(['432', '436'])
    expect(server.own.teams).toHaveLength(2)
    // Nothing is asked for again after a change that worked.
    expect(server.asked).toEqual(['load', '+436'])
  })

  it('undoes only the change that failed, and says why', async () => {
    server.failures.push('offline')
    void store.change(star(gs, false))
    void store.change(star(fb))
    expect(teams()).toEqual(['436'])
    await store.settled()

    expect(teams()).toEqual(['432', '436'])
    expect(store.getSnapshot().problem).toBe('offline')
    void store.change({ kind: 'match', match, preference: 'mute' })
    expect(store.getSnapshot().problem).toBeNull()
    expect(store.getSnapshot().data?.alerts.muted).toEqual([match])
  })

  it('sends on and off in the order they were clicked', async () => {
    const release = server.hold()
    for (const on of [true, false, true, false]) void store.change(star(fb, on))
    release()
    await store.settled()

    expect(server.asked.slice(1)).toEqual(['+436', '-436', '+436', '-436'])
    expect(teams()).toEqual(['432'])
    expect(server.own.teams).toEqual([gs])
  })

  it('takes over what another device changed without losing a click that is on its way', async () => {
    server.own.teams = []
    const release = server.hold()
    void store.refresh()
    void store.refresh()
    void store.change(star(fb))
    expect(teams()).toEqual(['432', '436'])
    release()
    await store.settled()

    expect(teams()).toEqual(['436'])
    // Two wishes to look again were one request.
    expect(server.asked).toEqual(['load', 'load', '+436'])
  })

  it('chooses again on top of what another device chose first', async () => {
    server.own.preferences = { language: 'tr', theme: 'light', showOdds: null, version: 5 }
    await store.change({ kind: 'preferences', set: { theme: 'dark' } })

    expect(store.getSnapshot()).toMatchObject({ problem: null, data: { preferences: { language: 'tr', theme: 'dark', version: 6 } } })
    expect(server.asked).toEqual(['load', 'preferences', 'load', 'preferences'])
  })

  it('has nothing left once it is closed, whatever was still on its way', async () => {
    const release = server.hold()
    void store.change(star(fb))
    void store.change({ kind: 'preferences', set: { theme: 'light' } })
    await Promise.resolve()
    store.close()
    expect(store.getSnapshot().data).toBeNull()
    release()
    await store.settled()

    expect(store.getSnapshot()).toEqual({ data: null, failed: false, problem: null })
    // The one that had been sent; the other never was, or it might have reached the next account.
    expect(server.asked).toEqual(['load', '+436'])
  })

  it('does not choose again once it is closed: somebody else may be signed in by then', async () => {
    server.own.preferences = { ...server.own.preferences, version: 5 }
    const [load, opened] = [server.load, store]
    server.load = async () => {
      opened.close()
      return load()
    }
    await store.change({ kind: 'preferences', set: { theme: 'light' } })

    expect(server.asked).toEqual(['load', 'preferences', 'load'])
    expect(server.own.preferences.theme).toBeNull()
  })

  it('says that it could not be loaded, and then loads', async () => {
    server = fakeServer({ teams: [gs] })
    server.failures.push('unavailable')
    store = new AccountStore(server)
    const heard = vi.fn()
    store.subscribe(heard)
    store.open()
    await store.settled()
    expect(store.getSnapshot()).toMatchObject({ data: null, failed: true })

    await store.refresh()
    expect(store.getSnapshot().failed).toBe(false)
    expect(teams()).toEqual(['432'])
    // Later trouble leaves what is there.
    server.failures.push('offline')
    await store.refresh()
    expect([teams(), store.getSnapshot().failed]).toEqual([['432'], false])
    expect(heard).toHaveBeenCalled()
  })
})
