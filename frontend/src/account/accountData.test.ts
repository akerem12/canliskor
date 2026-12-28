import { afterEach, describe, expect, it, vi } from 'vitest'
import { readDevice } from '../deviceStorage'
import { stubDevice } from '../testDevice'
import type { Bootstrap } from './accountData'
import { applyChange, fromBootstrap, nothingYet } from './accountData'
import { HintStorageKey, parseHint, writeHint } from './accountHint'

const preferences = { language: null, theme: null, showOdds: null, version: 3 }
const answer: Bootstrap = {
  user: { key: 'a' },
  preferences,
  favorites: { teams: [{ teamId: '432', leagueCode: 'tur.1', name: null, logoUrl: null }], leagues: [{ code: 'tur.1', name: 'Turkish Super Lig' }] },
  matches: [
    { matchId: '1', leagueCode: 'tur.1', kickoff: '2026-10-09T20:00:00Z', preference: 'watch' },
    { matchId: '2', leagueCode: 'tur.1', kickoff: '2026-10-09T20:00:00Z', preference: 'mute' },
  ],
}

describe('the data of an account', () => {
  it('has the matches in the lists the bell goes by', () => {
    const { alerts } = fromBootstrap(answer, null)
    expect([alerts.matches.map(m => m.id), alerts.muted.map(m => m.id)]).toEqual([['1'], ['2']])
  })

  it('keeps a name the page knows while the server does not', () => {
    const named = applyChange(nothingYet, { kind: 'team', on: true, team: { teamId: '432', leagueCode: 'tur.1', name: 'Galatasaray', logoUrl: 'x' } })
    expect(fromBootstrap(answer, named).favorites.teams[0]).toMatchObject({ name: 'Galatasaray', logoUrl: 'x' })
    expect(fromBootstrap(answer, null).favorites.teams[0].name).toBe('')
  })

  it('has a match in one list only, and a change made twice once', () => {
    const [match] = fromBootstrap(answer, null).alerts.matches
    const muted = applyChange(fromBootstrap(answer, null), { kind: 'match', match, preference: 'mute' })
    expect([muted.alerts.matches.length, muted.alerts.muted.map(m => m.id)]).toEqual([0, ['2', '1']])
    expect(applyChange(muted, { kind: 'match', match, preference: 'mute' }).alerts.muted).toHaveLength(2)
    expect(applyChange(muted, { kind: 'match', match, preference: null }).alerts.muted.map(m => m.id)).toEqual(['2'])
    const league = { code: 'tur.1', name: 'x' }
    expect(applyChange(muted, { kind: 'league', league, on: true }).favorites.leagues).toHaveLength(1)
    expect(applyChange(muted, { kind: 'league', league, on: false }).favorites.leagues).toHaveLength(0)
  })
})

describe('the players of an account', () => {
  const player = { playerId: '9', leagueCode: 'tur.1', name: 'Icardi', team: null, alerts: ['goal' as const], muted: false }
  const with9 = (entry: object = {}): Bootstrap =>
    ({ ...answer, favorites: { ...answer.favorites, players: [{ playerId: '9', leagueCode: 'tur.1', alerts: ['card', 'unheard-of', 'goal'], muted: true, name: null, team: null, ...entry }] } })

  it('are none with a server that does not know of any', () => {
    expect(fromBootstrap(answer, null).favorites.players).toEqual([])
  })

  it('come with what was chosen, and keep a name the page knows', () => {
    expect(fromBootstrap(with9(), applyChange(nothingYet, { kind: 'player', player, on: true })).favorites.players)
      .toEqual([{ ...player, alerts: ['goal', 'card'], muted: true }])
    expect(fromBootstrap(with9({ name: 'M. Icardi' }), null).favorites.players[0]).toMatchObject({ name: 'M. Icardi', team: null })
    expect(fromBootstrap(with9(), null).favorites.players[0].name).toBe('')
  })

  it('stay in their place when something else is chosen for them', () => {
    const two = [player, { ...player, playerId: '10' }].reduce((data, p) => applyChange(data, { kind: 'player', player: p, on: true }), nothingYet)
    const muted = applyChange(two, { kind: 'player', player: { ...player, muted: true }, on: true })
    expect(muted.favorites.players.map(p => [p.playerId, p.muted])).toEqual([['9', true], ['10', false]])
    expect(applyChange(muted, { kind: 'player', player, on: false }).favorites.players.map(p => p.playerId)).toEqual(['10'])
  })
})

describe('the note that somebody is signed in here', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('says how the page should look and nothing about who it is', () => {
    const stored = stubDevice()
    writeHint({ language: 'tr', theme: 'light' })
    expect(JSON.parse(stored.get(HintStorageKey)!)).toEqual({ language: 'tr', theme: 'light' })
    expect(parseHint(readDevice(HintStorageKey))).toEqual({ language: 'tr', theme: 'light' })
    writeHint(null)
    expect(stored.size).toBe(0)
    expect(parseHint(null)).toBeNull()
  })

  it('still says that somebody is when it is damaged', () => {
    expect(parseHint('{no')).toEqual({ language: null, theme: null })
    expect(parseHint('{"theme":"sepia","language":7}')).toEqual({ language: null, theme: null })
  })
})
