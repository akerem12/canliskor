import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { stubDevice } from '../testDevice'
import { AccountError, resetAccountClient } from './api'
import { carryOver, carryOverAlone, declineTransfer, findNow } from './carryOver'
import type { DeviceTexts, TransferPayload } from './transfer'
import { entriesOf, findOnDevice, isAnswer, isAnything, parseNotes, TransferStorageKey } from './transfer'

const Now = Date.parse('2026-10-09T18:00:00Z')
const nothing: DeviceTexts = { favorites: null, alerts: null, language: null, theme: null, odds: null }
const gs = { teamId: '432', leagueCode: 'tur.1', name: 'Galatasaray', logoUrl: null }
const fb = { teamId: '436', leagueCode: 'tur.1', name: 'Fenerbahce', logoUrl: null }
const league = { code: 'eng.1', name: 'English Premier League' }
const match = (id: string, kickoff = '2026-10-09T23:00:00+03:00') => ({ id, leagueCode: 'tur.1', kickoff })
const find = (texts: Partial<Record<keyof DeviceTexts, unknown>>) => findOnDevice({
  ...nothing,
  ...Object.fromEntries(Object.entries(texts).map(([key, value]) => [key, typeof value === 'string' ? value : JSON.stringify(value)])),
}, Now)

describe('what a guest kept on this device', () => {
  it('is nothing on a new device', () => {
    expect(find({})).toMatchObject({ teams: [], leagues: [], matches: [], damaged: 0, over: 0 })
    expect(isAnything(find({ language: 'tr', theme: 'light', odds: 'on' }))).toBe(false)
  })

  it('is read from all the places it is in', () => {
    const found = find({ favorites: { teams: [gs], leagues: [league] }, alerts: { matches: [match('1')], muted: [match('2')] }, language: 'tr', theme: 'light', odds: 'on' })
    expect(entriesOf(found)).toEqual(['team:432', 'league:eng.1', 'match:2', 'match:1'])
    expect(found.matches).toContainEqual({ match: { id: '1', leagueCode: 'tur.1', kickoff: '2026-10-09T20:00:00.000Z' }, preference: 'watch' })
    expect(found.preferences).toEqual({ language: 'tr', theme: 'light', showOdds: true })
  })

  it('takes what older versions wrote down by themselves for no choice', () => {
    expect(find({ language: 'de', theme: 'dark', odds: 'off' }).preferences).toEqual({ language: null, theme: null, showOdds: null })
  })

  it('loses nothing but the damaged entries, and counts those', () => {
    const found = find({
      favorites: { teams: [gs, null, 'x', { teamId: '5' }, { teamId: '6', leagueCode: 'tur.1' }], leagues: 7 },
      alerts: { matches: [match('1'), match('2', 'soon'), match('3', '+012345-01-01T00:00:00Z')], muted: [{}] },
    })
    expect(entriesOf(found)).toEqual(['team:432', 'team:6', 'match:1'])
    expect(found.damaged).toBe(7)
    expect(entriesOf(find({ favorites: '{"teams":[', alerts: { matches: [match('1')] } }))).toEqual(['match:1'])
    expect(find({ favorites: '{"teams":[', alerts: '[]' }).damaged).toBe(2)
  })

  it('has each thing once, and a mute counts more than a watch', () => {
    const found = find({ favorites: { teams: [gs, gs, { ...gs, leagueCode: 'uefa.champions' }] }, alerts: { matches: [match('1'), match('1')], muted: [match('1')] } })
    expect(found.teams).toEqual([gs])
    expect(found.matches.map(m => m.preference)).toEqual(['mute'])
  })

  it('leaves out matches that kicked off over a day ago', () => {
    const found = find({ alerts: { matches: [match('1', '2026-10-08T17:59:00Z'), match('2', '2026-10-08T18:01:00Z')] } })
    expect([entriesOf(found), found.over]).toEqual([['match:2'], 1])
  })
})

const icardi = { playerId: '9', leagueCode: 'tur.1', name: 'Icardi', team: null, alerts: ['goal', 'card'], muted: false }

describe('the players among it', () => {
  it('are read one by one: a damaged one costs only itself', () => {
    const found = find({ favorites: { players: [icardi, { ...icardi }, { playerId: 'x', leagueCode: 'tur.1' }, { playerId: '10', leagueCode: 'tur.1', alerts: 'all', muted: 1 }] } })
    expect(entriesOf(found)).toEqual(['player:9', 'player:10'])
    expect(found.damaged).toBe(1)
    expect(found.players[1]).toMatchObject({ name: '10', muted: false })
    expect(found.players[1].alerts).toHaveLength(9)
    expect(isAnything(found)).toBe(true)
  })
})

describe('carrying it over', () => {
  let stored: Map<string, string>
  let sent: ({ importId: string } & TransferPayload)[]
  /** What the server says, in turn; then always that everything is new. */
  let answers: (() => Response | Promise<Response>)[]
  const ok = (rejected: object[] = []) => new Response(JSON.stringify({ added: { teams: 1, leagues: 0, matches: 0 }, rejected }))
  const favorites = () => JSON.parse(stored.get('canliskor.favorites.v1') ?? 'null') as { teams: unknown[] } | null
  const notes = () => parseNotes(stored.get(TransferStorageKey) ?? null)
  const put = (key: 'favorites' | 'alerts', value: unknown) => stored.set(`canliskor.${key}.v1`, JSON.stringify(value))
  const codeOf = (asking: Promise<unknown>) => asking.then(() => null, (e: unknown) => (e as AccountError).code)

  beforeEach(() => {
    vi.useFakeTimers({ now: Now, toFake: ['Date'] })
    stored = stubDevice()
    resetAccountClient()
    vi.stubGlobal('navigator', {})
    ;[sent, answers] = [[], []]
    vi.stubGlobal('fetch', async (_: string, init: RequestInit) => {
      sent.push(JSON.parse(init.body as string))
      return (answers.shift() ?? ok)()
    })
    put('favorites', { teams: [gs, fb], leagues: [league] })
  })
  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  it('takes off this device what has arrived, and nothing of the device’s own settings', async () => {
    put('alerts', { matches: [match('1')], muted: [match('1'), match('2')] })
    stored.set('canliskor.language.v1', 'tr')
    stored.set('canliskor.pushToken.v1', 'token')
    stored.set('canliskor.deviceId.v1', 'device')

    expect(await carryOver('ada')).toMatchObject({ added: { teams: 1 }, left: [], damaged: 0 })

    expect([...stored.keys()].sort()).toEqual(['canliskor.deviceId.v1', 'canliskor.language.v1', 'canliskor.pushToken.v1'])
    expect(sent[0].matches.map(m => [m.matchId, m.preference])).toEqual([['1', 'mute'], ['2', 'mute']])
    // Which device it is, and where it gets notifications, is no part of it.
    expect(JSON.stringify(sent)).not.toMatch(/token|device/)
    expect(await carryOver('ada')).toBeNull()
  })

  it.each([
    ['the connection is lost', () => Promise.reject(new TypeError('Failed to fetch')), 'offline'],
    ['the server is away', () => new Response('<html>', { status: 502 }), 'unavailable'],
    ['the session has ended', () => new Response('{"code":"signed_out"}', { status: 401 }), 'signed_out'],
    ['the answer is not the server’s', () => new Response('{"welcome":"to the hotel"}'), 'unexpected'],
  ])('keeps everything when %s, and sends the very same again', async (_, answer, code) => {
    const before = stored.get('canliskor.favorites.v1')
    answers = [answer]

    expect(await codeOf(carryOver('ada'))).toBe(code)
    expect(stored.get('canliskor.favorites.v1')).toBe(before)
    expect(notes().agreed.ada).toBeDefined()

    // Changed since: this transfer stays the one that was agreed to, or it would count as another.
    put('favorites', { teams: [gs, fb, { ...gs, teamId: '9' }], leagues: [] })
    await carryOver('ada')
    expect(sent[1]).toEqual(sent[0])
    expect(favorites()?.teams).toEqual([{ ...gs, teamId: '9' }])
    expect(notes().agreed).toEqual({})
  })

  it('forgets a transfer the server will never take, and keeps the favourites', async () => {
    answers = [() => new Response('{"code":"too_many"}', { status: 422 })]
    expect(await codeOf(carryOver('ada'))).toBe('too_many')
    expect(notes().agreed).toEqual({})
    expect(favorites()?.teams).toHaveLength(2)
    await carryOver('ada')
    expect(sent[1].importId).not.toBe(sent[0].importId)
  })

  it('names what was refused, leaves it here and does not ask again by itself', async () => {
    put('favorites', { teams: [gs, fb, { broken: true }], leagues: [league] })
    answers = [() => ok([{ kind: 'team', id: '436', reason: 'too_many' }, { kind: 'league', id: 'eng.1', reason: 'unknown_league' }])]

    const outcome = await carryOver('ada')

    expect(outcome?.left).toEqual([{ name: 'Fenerbahce', reason: 'too_many' }, { name: 'English Premier League', reason: 'unknown_league' }])
    expect(outcome?.damaged).toBe(1)
    expect(favorites()).toEqual({ teams: [fb, { broken: true }], leagues: [league] })
    expect(notes().answered.ada).toEqual(['team:436', 'league:eng.1'])
  })

  it('leaves alone what another tab changed meanwhile', async () => {
    put('alerts', { matches: [match('1'), match('2')], muted: [] })
    answers = [() => {
      put('favorites', { teams: [fb, { ...gs, teamId: '9' }], leagues: [] })
      put('alerts', { matches: [match('1')], muted: [match('2')] })
      return ok()
    }]

    await carryOver('ada')

    expect(favorites()?.teams).toEqual([{ ...gs, teamId: '9' }])
    expect(JSON.parse(stored.get('canliskor.alerts.v1')!)).toEqual({ matches: [], muted: [match('2')] })
  })

  const added = (players?: number) => () => new Response(JSON.stringify({ added: { teams: 0, leagues: 0, matches: 0, players }, rejected: [] }))

  it('takes the players along with what was chosen for them', async () => {
    put('favorites', { teams: [], leagues: [], players: [icardi, { ...icardi, playerId: '10', muted: true }] })
    answers = [added(2)]

    expect(await carryOver('ada')).toMatchObject({ added: { players: 2 }, left: [] })

    expect(sent[0].players).toEqual([
      { playerId: '9', leagueCode: 'tur.1', alerts: ['goal', 'card'], muted: false }, { playerId: '10', leagueCode: 'tur.1', alerts: ['goal', 'card'], muted: true },
    ])
    expect(favorites()).toBeNull()
  })

  it('leaves the players here when the server does not know of any, or something else was chosen since', async () => {
    put('favorites', { teams: [], leagues: [], players: [icardi] })
    answers = [added()]
    expect(await carryOver('ada')).toMatchObject({ added: { players: 0 } })
    expect(favorites()).toMatchObject({ players: [icardi] })

    answers = [() => {
      put('favorites', { teams: [], leagues: [], players: [{ ...icardi, alerts: ['best'] }] })
      return added(1)()
    }]
    await carryOver('ada')
    expect(favorites()).toMatchObject({ players: [{ alerts: ['best'] }] })
  })

  it('finishes a transfer that was agreed to before there were players', async () => {
    const payload = { teams: [{ teamId: '432', leagueCode: 'tur.1' }], leagues: [], matches: [], preferences: { language: null, theme: null, showOdds: null } }
    stored.set(TransferStorageKey, JSON.stringify({ agreed: { ada: { importId: 'old', payload } }, answered: {} }))
    put('favorites', { teams: [gs], leagues: [], players: [icardi] })
    answers = [added(0)]

    await carryOver('ada')

    expect(sent[0]).toEqual({ importId: 'old', ...payload })
    expect(favorites()).toEqual({ teams: [], leagues: [], players: [icardi] })
  })

  it('is one transfer in two tabs', async () => {
    let last: Promise<unknown> = Promise.resolve()
    vi.stubGlobal('navigator', { locks: { request: (_: string, run: () => Promise<unknown>) => (last = last.then(run)) } })
    const outcomes = await Promise.all([carryOverAlone('ada'), carryOverAlone('ada')])
    expect([sent.length, outcomes[1]]).toEqual([1, null])
  })

  it('is one transfer in two tabs without locks as well: the same id goes out twice', async () => {
    await Promise.all([carryOverAlone('ada'), carryOverAlone('ada')])
    expect([sent.length, sent[1]?.importId]).toEqual([2, sent[0].importId])
    expect(favorites()).toBeNull()
  })

  it('does not finish one person’s transfer for another', async () => {
    answers = [() => Promise.reject(new TypeError('Failed to fetch'))]
    await codeOf(carryOver('ada'))
    await carryOver('bob')
    expect(sent[1].importId).not.toBe(sent[0].importId)
    expect(Object.keys(notes().agreed)).toEqual(['ada'])
  })

  it('remembers a no, for this account and what was asked about', () => {
    declineTransfer('ada')
    expect(notes().answered).toEqual({ ada: ['team:432', 'team:436', 'league:eng.1'] })
    expect(favorites()?.teams).toHaveLength(2)
  })

  it('works where nothing can be stored: there is nothing to carry over', async () => {
    stubDevice(false)
    expect(isAnything(findNow())).toBe(false)
    expect(await carryOver('ada')).toBeNull()
    expect(sent).toEqual([])
  })
})

describe('reading what was noted down', () => {
  it('drops whatever is damaged', () => {
    expect(parseNotes(null)).toEqual({ agreed: {}, answered: {} })
    expect(parseNotes('{"agreed":{"a":{"importId":1}},"answered":{"a":"x","b":["team:1"]}}')).toEqual({ agreed: {}, answered: { b: ['team:1'] } })
    expect(isAnswer(null)).toBe(false)
    expect(isAnswer({ added: { teams: 1, leagues: 0, matches: 0 }, rejected: [null] })).toBe(false)
  })
})
