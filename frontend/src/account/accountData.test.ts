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
