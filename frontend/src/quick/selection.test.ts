import { describe, expect, it } from 'vitest'
import type { Favorites } from '../favorites/favorites'
import { noFavorites } from '../favorites/favorites'
import { league, match } from '../testMatch'
import { findMatch, nextSuggestion } from './selection'

const today = '2026-12-26', tomorrow = '2026-12-27'
const favorite = (teamId: string): Favorites => ({ teams: [{ leagueCode: 'tur.1', teamId, name: teamId, logoUrl: null }], leagues: [] })
const day = [league('eng.1', match('1', 'Finished'), match('2', 'Live')), league('tur.1', match('3', 'HalfTime'), match('4'))]

describe('the match shown before one is chosen', () => {
  it('is the first live one', () => {
    expect(nextSuggestion(null, today, day, noFavorites)).toEqual({ leagueCode: 'eng.1', matchId: '2', date: today })
  })

  it("is a favourite's live match before any other", () => {
    expect(nextSuggestion(null, today, day, favorite('3a'))?.matchId).toBe('3')
    // One of theirs that hasn't kicked off yet is no reason to hide what is on.
    expect(nextSuggestion(null, today, day, favorite('4h'))?.matchId).toBe('2')
  })

  it('is none on a day without a live one', () => {
    expect(nextSuggestion(null, today, [league('tur.1', match('4'), match('5', 'Postponed'))], noFavorites)).toBeNull()
  })

  it('stays when it ends or a favourite kicks off, and is the same object, so nothing is asked for again', () => {
    const shown = nextSuggestion(null, today, day, noFavorites)
    const later = [league('eng.1', match('2', 'Finished')), league('tur.1', match('3', 'Live'))]
    expect(nextSuggestion(shown, today, later, favorite('3h'))).toBe(shown)
  })

  it('is looked for again on another day, or when it is gone', () => {
    const shown = nextSuggestion(null, today, day, noFavorites)
    expect(nextSuggestion(shown, tomorrow, [league('tur.1', match('9'))], noFavorites)).toBeNull()
    expect(nextSuggestion(shown, today, [league('tur.1', match('3', 'Live'))], noFavorites)?.matchId).toBe('3')
  })
})

it('finds a match by its league and number', () => {
  expect(findMatch(day, { leagueCode: 'tur.1', matchId: '4' })?.status).toBe('Scheduled')
  expect(findMatch(day, { leagueCode: 'eng.1', matchId: '4' })).toBeUndefined()
})
