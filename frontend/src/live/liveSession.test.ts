import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '../api/http'
import type { LeagueMatches, Match, MatchDay, MatchDetail, MatchUpdatedMessage } from '../api/types'
import type { ConnectionStatus, LiveConnection } from './liveSession'
import { LiveSession } from './liveSession'
import type { ScoresState } from './matchState'
import { initialState } from './matchState'

const Minute = 60_000

const match = (id: string, overrides: Partial<Match> = {}): Match => ({
  id, leagueCode: 'tur.1', kickoff: '2026-10-09T20:00:00+03:00', status: 'Live', clock: "20'",
  homeTeam: { id: 'h', name: 'Galatasaray', shortName: 'GS', logoUrl: null },
  awayTeam: { id: 'a', name: 'Kasimpasa', shortName: 'KAS', logoUrl: null },
  score: { home: 0, away: 0 }, venue: null, odds: null, ...overrides,
})
const league = (code: string, ...matches: Match[]): LeagueMatches => ({ code, name: code, lastUpdatedUtc: '2026-10-09T17:20:00Z', matches })
const day = (leagues: LeagueMatches[], overrides: Partial<MatchDay> = {}): MatchDay =>
  ({ date: '2026-10-09', leagues, completeness: 'Complete', missingLeagues: [], version: '1', ...overrides })
const goal = (id: string, home: number): MatchUpdatedMessage => ({ match: match(id, { score: { home, away: 0 } }), scoreChanged: true, statusChanged: false })

class Connection implements LiveConnection {
  connectionId = 'c1'
  isStopped = false
  readonly calls: string[] = []
  answers: Promise<unknown> = Promise.resolve()
  private readonly handlers = new Map<string, (message: never) => void>()
  private closed = () => {}
  private readonly refused: boolean

  constructor(refused = false) {
    this.refused = refused
  }

  start = async () => {
    if (this.refused) throw new Error('No connection')
  }
  stop = async () => {
    this.isStopped = true
    this.closed()
  }
  invoke = async (method: string, ...args: unknown[]) => {
    this.calls.push(`${method} ${args.join(' ')}`)
    return this.answers
  }
  on = (method: string, handler: (...args: never[]) => void) => void this.handlers.set(method, handler)
  onclose = (callback: () => void) => {
    this.closed = callback
  }
  push = (method: string, message: object) => this.handlers.get(method)?.(message as never)
  breakDown = () => this.closed()
}

/** A page, the server it asks, and everything the page was told. */
function open(options: { offset?: number; refused?: boolean; isNeededHidden?: boolean } = {}) {
  const site = {
    day: () => Promise.resolve(day([league('tur.1', match('1'))])),
    refused: options.refused ?? false,
    asked: [] as string[],
    connections: [] as Connection[],
    screen: initialState as ScoresState,
    status: 'connecting' as ConnectionStatus,
    error: null as unknown,
    updates: [] as [MatchUpdatedMessage, Match | undefined][],
    draws: 0,
  }
  const session = new LiveSession(
    {
      getDay: (date, signal) => {
        site.asked.push(date ?? 'today')
        return new Promise((resolve, reject) => {
          signal.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')))
          site.day().then(resolve, reject)
        })
      },
      getLive: async () => {
        site.asked.push('live')
        return []
      },
      getLeagues: async () => ['tur.1', 'eng.1'],
      connect: async () => {
        const connection = new Connection(site.refused)
        site.connections.push(connection)
        return connection
      },
    },
    {
      scores: state => {
        site.screen = state
        site.draws++
      },
      status: status => void (site.status = status),
      date: () => {},
      error: error => void (site.error = error),
      connection: () => {},
      accountChanged: () => {},
      updated: (...update) => void site.updates.push(update),
    },
    { offset: options.offset ?? 0, maxDaysAway: 7, isNeededHidden: () => options.isNeededHidden ?? false },
  )
  session.start()
  return { site, session, live: () => site.connections[site.connections.length - 1] }
}

const pass = (ms: number) => vi.advanceTimersByTimeAsync(ms)
/** Asked for the day on the screen (the days either side are fetched ahead and don't count). */
const loads = (asked: string[], since = 0) => asked.slice(since).filter(what => what === 'today').length

describe('LiveSession', () => {
  beforeEach(() => {
    vi.useFakeTimers({ now: new Date('2026-10-09T17:20:00Z') })
  })
  afterEach(() => {
    vi.useRealTimers()
  })

  it('shows the matches without waiting for the live connection', async () => {
    const { site, session } = open({ refused: true })
    await pass(1)

    expect(site.screen.loaded).toBe(true)
    expect(site.screen.leagues[0].matches[0].id).toBe('1')
    session.dispose()
  })

  it('asks once more after subscribing, then only listens', async () => {
    const { site, session, live } = open()
    await pass(1)

    expect(live().calls).toEqual(['SubscribeToLeagues tur.1,eng.1'])
    expect([site.status, loads(site.asked)]).toEqual(['live', 2])

    await pass(30 * Minute)
    expect(loads(site.asked)).toBe(2)
    live().push('MatchUpdated', goal('1', 1))
    expect(site.screen.leagues[0].matches[0].score).toEqual({ home: 1, away: 0 })
    expect(site.updates[0][1]?.score).toEqual({ home: 0, away: 0 })
    session.dispose()
  })

  it('does not draw anything anew if the second answer says the same', async () => {
    const { site, session } = open()
    await pass(1)

    expect(site.draws).toBe(1)
    session.dispose()
  })

  it('does not lose a goal that comes while the day is being asked for again', async () => {
    const { site, session, live } = open()
    await pass(1)
    let answer: (day: MatchDay) => void = () => {}
    site.day = () => new Promise(resolve => {
      answer = resolve
    })
    live().push('MatchListChanged', { leagueCode: 'eng.1', date: '2026-10-09' })
    await pass(3_000)

    live().push('MatchUpdated', goal('1', 1))
    expect(site.screen.leagues[0].matches[0].score?.home).toBe(1) // At once,
    answer(day([league('tur.1', match('1')), league('eng.1', match('2', { leagueCode: 'eng.1' }))])) // read just before it.
    await pass(1)

    expect(site.screen.leagues.map(l => l.matches[0].score?.home)).toEqual([1, 0])
    session.dispose()
  })

  it('goes on asking while the server is still getting its leagues, and says so', async () => {
    const { site, session } = open({ refused: true })
    site.day = async () => day([], { completeness: 'Loading', missingLeagues: ['tur.1', 'eng.1'] })
    await pass(1)
    expect([site.screen.completeness, site.screen.leagues.length]).toEqual(['Loading', 0])

    site.day = async () => day([league('tur.1', match('1'))], { completeness: 'Partial', missingLeagues: ['eng.1'] })
    await pass(3_000)
    expect([site.screen.completeness, site.screen.missingLeagues]).toEqual(['Partial', ['eng.1']])

    site.day = async () => day([league('tur.1', match('1')), league('eng.1')])
    await pass(Minute)
    expect(site.screen.completeness).toBe('Complete')
    session.dispose()
  })

  it('fetches the day once when many leagues change together', async () => {
    const { site, session, live } = open()
    await pass(1)
    const before = site.asked.length

    for (let i = 0; i < 14; i++) live().push('MatchListChanged', { leagueCode: `l${i}`, date: '2026-10-09' })
    await pass(5_000)
    expect(loads(site.asked, before)).toBe(1)

    // A day nobody is looking at.
    live().push('MatchListChanged', { leagueCode: 'tur.1', date: '2026-10-12' })
    await pass(5_000)
    expect(loads(site.asked, before)).toBe(1)
    session.dispose()
  })

  it('without a live connection asks regularly and tries to connect less and less often', async () => {
    const { site, session } = open({ refused: true })
    await pass(2 * Minute)

    expect(site.status).toBe('polling')
    expect(site.error).toBeNull()
    expect(loads(site.asked)).toBeGreaterThanOrEqual(8)
    expect(loads(site.asked)).toBeLessThanOrEqual(12)
    expect(site.connections.length).toBeLessThanOrEqual(9)

    // Nothing in play: no hurry.
    site.day = async () => day([league('tur.1', match('1', { status: 'Finished' }))])
    await pass(Minute)
    const before = site.asked.length
    await pass(4 * Minute)
    expect(loads(site.asked, before)).toBeLessThanOrEqual(6)
    session.dispose()
  })

  it('asks a server that does not answer less and less often, and recovers by itself', async () => {
    const { site, session } = open({ refused: true })
    site.day = () => Promise.reject(new ApiError('offline', 'gone'))
    await pass(5 * Minute)

    expect(site.status).toBe('offline')
    expect(site.screen.loaded).toBe(false)
    expect(loads(site.asked)).toBeLessThanOrEqual(13)

    site.day = async () => day([league('tur.1', match('1'))])
    site.refused = false
    await pass(Minute)
    expect([site.status, site.screen.loaded, site.error]).toEqual(['live', true, null])
    session.dispose()
  })

  it('connects again after a break, subscribes to everything and catches up', async () => {
    const { site, session, live } = open()
    const watched = { leagueCode: 'tur.1', matchId: '1', onDetail: vi.fn(), onMissed: vi.fn() }
    session.watch(watched)
    await pass(1)
    expect(live().calls).toContain('SubscribeToMatch tur.1 1')
    expect(watched.onMissed).not.toHaveBeenCalled()

    live().breakDown()
    expect(site.status).toBe('reconnecting')
    site.day = async () => day([league('tur.1', match('1', { score: { home: 3, away: 0 } }))])
    await pass(1_000)

    expect(site.connections.length).toBe(2)
    expect(live().calls).toEqual(['SubscribeToLeagues tur.1,eng.1', 'SubscribeToMatch tur.1 1'])
    expect([site.status, site.screen.leagues[0].matches[0].score?.home]).toEqual(['live', 3])
    expect(watched.onMissed).toHaveBeenCalledTimes(1)

    const detail = { match: match('1'), lastUpdatedUtc: '2026-10-09T17:30:00Z' } as MatchDetail
    live().push('MatchDetailUpdated', detail)
    expect(watched.onDetail).toHaveBeenCalledWith(detail)
    session.dispose()
  })

  it('lets go of the connection when nobody has looked for a while, and is current again on return', async () => {
    const { site, session, live } = open()
    await pass(1)
    session.setVisible(false)
    await pass(4 * Minute)
    expect(live().isStopped).toBe(false)
    await pass(2 * Minute)
    expect(live().isStopped).toBe(true)

    const before = site.asked.length
    await pass(60 * Minute)
    expect([site.asked.length, site.connections.length]).toEqual([before, 1])

    site.day = async () => day([league('tur.1', match('1', { status: 'Finished' }))])
    session.setVisible(true)
    await pass(1)
    expect([site.status, site.screen.leagues[0].matches[0].status]).toEqual(['live', 'Finished'])
    expect(site.connections.length).toBe(2)
    session.dispose()
  })

  it('stays connected while hidden if the alerts come from the page', async () => {
    const { session, live } = open({ isNeededHidden: true })
    await pass(1)
    session.setVisible(false)
    await pass(60 * Minute)

    expect(live().isStopped).toBe(false)
    session.dispose()
  })

  it('notices on return that the phone has cut the connection', async () => {
    const { site, session, live } = open({ isNeededHidden: true })
    await pass(1)
    session.setVisible(false)
    await pass(10 * Minute)
    live().answers = new Promise(() => {})
    session.setVisible(true)
    await pass(5_001)

    expect(site.connections.length).toBe(2)
    expect(site.status).toBe('live')
    session.dispose()
  })

  it('makes one connection when the app comes back, whoever says so first', async () => {
    const { site, session } = open()
    await pass(1)
    session.setVisible(false)
    session.setActive(false)
    await pass(10 * Minute)
    session.setActive(true)
    session.setVisible(true)
    await pass(1)

    expect(site.connections.length).toBe(2)
    session.dispose()
  })

  it('drops what was asked for the day before the change', async () => {
    const { site, session } = open()
    await pass(1)
    let answer: (day: MatchDay) => void = () => {}
    site.day = () => new Promise(resolve => {
      answer = resolve
    })
    session.show(3)
    const late = answer
    await pass(1)
    expect(site.screen.loaded).toBe(false)
    session.show(4)
    late(day([league('tur.1', match('late'))]))
    await pass(1)
    expect(site.screen.loaded).toBe(false)

    answer(day([league('tur.1', match('4'))]))
    await pass(1)
    expect(site.screen.leagues[0].matches[0].id).toBe('4')
    expect(site.asked).toEqual(expect.arrayContaining(['2026-10-12', '2026-10-13']))
    session.dispose()
  })

  it('moves on at midnight, and until morning also asks for what is still in play of yesterday', async () => {
    const { site, session } = open()
    await pass(1)
    expect(site.asked).not.toContain('live')
    const before = site.asked.length

    await pass(4 * 60 * Minute) // 00:20 in Istanbul.
    expect(site.asked.slice(before)).toContain('live')
    expect(loads(site.asked, before)).toBe(1)
    session.dispose()
  })

  it('follows one match at a time', async () => {
    const { session, live } = open()
    const watched = (matchId: string) => ({ leagueCode: 'tur.1', matchId, onDetail: vi.fn(), onMissed: vi.fn() })
    const [first, second] = [watched('1'), watched('2')]
    session.watch(first)
    await pass(1)

    session.unwatch(first)
    session.watch(second)
    // Late, after the other one has been chosen: ends nothing that is still wanted.
    session.unwatch(first)
    await pass(1)
    expect(live().calls.slice(1)).toEqual([
      'SubscribeToMatch tur.1 1', 'UnsubscribeFromMatch tur.1 1', 'SubscribeToMatch tur.1 2', 'UnsubscribeFromMatch tur.1 1',
    ])

    live().push('MatchDetailUpdated', { match: match('1'), lastUpdatedUtc: '2026-10-09T17:30:00Z' })
    live().push('MatchDetailUpdated', { match: match('2'), lastUpdatedUtc: '2026-10-09T17:30:00Z' })
    expect(first.onDetail).not.toHaveBeenCalled()
    expect(second.onDetail).toHaveBeenCalledTimes(1)
    session.dispose()
  })

  it('leaves nothing behind when the page is closed', async () => {
    const { site, session, live } = open()
    session.dispose()
    expect(vi.getTimerCount()).toBe(0)

    const second = open()
    await pass(1)
    second.live().push('MatchListChanged', { leagueCode: 'tur.1', date: '2026-10-09' })
    second.session.setVisible(false)
    second.session.dispose()
    expect(vi.getTimerCount()).toBe(0)
    expect(second.live().isStopped).toBe(true)
    expect([site.connections.length, live()]).toEqual([0, undefined])
  })
})
