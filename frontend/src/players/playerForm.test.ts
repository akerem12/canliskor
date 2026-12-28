import { describe, expect, it } from 'vitest'
import type { PlayerForm, PlayerNumbers } from '../api/types'
import { match } from '../testMatch'
import { betterOf, figuresOf, figuresOfForm, formatValue, isEnough, spansOf, valueOf } from './playerForm'

const numbers = (some: Partial<PlayerNumbers> = {}): PlayerNumbers => ({
  matches: 0, starts: 0, minutes: 0, goals: 0, assists: 0, shots: 0, shotsOnTarget: 0, tackles: 0, foulsCommitted: 0, foulsSuffered: 0,
  yellowCards: 0, redCards: 0, saves: 0, goalsConceded: 0, cleanSheets: 0,
  passes: null, accuratePasses: null, keyPasses: null, interceptions: null, recoveries: null, duels: null, duelsWon: null, ...some,
})

describe('numbers per 90 minutes', () => {
  const season = numbers({ matches: 15, minutes: 1155, goals: 10, passes: 589, accuratePasses: 489 })

  it('take the minutes into account, and numbers per match the matches', () => {
    expect(valueOf(season, 'goals', 'per90', 'season')).toBeCloseTo(0.779, 3)
    expect(valueOf(season, 'goals', 'perMatch', 'season')).toBeCloseTo(0.667, 3)
    expect(valueOf(season, 'goals', 'total', 'season')).toBe(10)
    // A share of the passes is the same however one counts.
    expect(valueOf(season, 'passAccuracy', 'per90', 'season')).toBe(valueOf(season, 'passAccuracy', 'total', 'season'))
  })

  it('need enough of them, by the stretch they are of', () => {
    const minutes = (played: number) => numbers({ matches: 5, minutes: played, goals: 1 })
    expect(valueOf(minutes(449), 'goals', 'per90', 'season')).toBeNull()
    expect(valueOf(minutes(450), 'goals', 'per90', 'season')).toBe(0.2)
    expect(isEnough(minutes(299), 'per90', 'lastTen')).toBe(false)
    expect(isEnough(minutes(180), 'per90', 'lastFive')).toBe(true)
    expect(isEnough(numbers({ matches: 2, minutes: 180 }), 'perMatch', 'season')).toBe(false)
    expect(isEnough(numbers(), 'total', 'season')).toBe(false)
  })

  it('do not make a zero of what is not counted', () => {
    expect(valueOf(season, 'interceptions', 'total', 'season')).toBeNull()
    expect(formatValue(null, 'interceptions', 'total', 'tr-TR')).toBe('–')
    expect(figuresOf(false, season)).toContain('passAccuracy')
    expect(figuresOf(false, season)).not.toContain('interceptions')
    // Of two players, only what is known of both.
    expect(figuresOf(false, season, numbers({ matches: 1 }))).not.toContain('accuratePasses')
  })

  it('are different ones for goalkeepers', () => {
    const keeper = numbers({ matches: 4, minutes: 360, cleanSheets: 1, saves: 12 })
    expect(figuresOf(true, keeper)).toEqual(['saves', 'goalsConceded', 'cleanSheets'])
    expect(valueOf(keeper, 'cleanSheets', 'total', 'season')).toBe(1)
    expect(valueOf(keeper, 'cleanSheets', 'perMatch', 'season')).toBe(25)
  })

  it('are written in the language’s own way, as exact as makes sense', () => {
    expect(formatValue(0.7792, 'goals', 'per90', 'tr-TR')).toBe('0,78')
    expect(formatValue(38.104, 'accuratePasses', 'per90', 'en-GB')).toBe('38.1')
    expect(formatValue(1155, 'accuratePasses', 'total', 'tr-TR')).toBe('1.155')
    expect(formatValue(83.02, 'passAccuracy', 'per90', 'tr-TR')).toBe('%83')
    expect(formatValue(1, 'cleanSheets', 'total', 'tr-TR')).toBe('1')
  })
})

describe('the stretches shown', () => {
  const form = (played: number): PlayerForm => ({
    leagueCode: 'tur.1', playerId: '9', lastUpdatedUtc: '', season: numbers({ matches: played }), lastTen: numbers(), lastFive: numbers(),
    matches: Array.from({ length: Math.min(10, played) }, (_, i) => ({ match: match(`${i}`, 'Finished'), teamId: '1', numbers: numbers() })),
  })

  it('are only those that say something new', () => {
    expect(spansOf(form(5))).toEqual(['season'])
    expect(spansOf(form(8))).toEqual(['season', 'lastFive'])
    expect(spansOf(form(10))).toEqual(['season', 'lastFive'])
    expect(spansOf(form(11))).toEqual(['season', 'lastTen', 'lastFive'])
  })

  it('leave out what is only counted for a season, unless there is only the season', () => {
    const whole = numbers({ matches: 8, recoveries: 30, interceptions: 5 })
    const eight = { ...form(8), season: whole, lastFive: numbers({ matches: 5, interceptions: 3 }) }
    expect(figuresOfForm(false, eight)).toContain('interceptions')
    expect(figuresOfForm(false, eight)).not.toContain('recoveries')
    expect(figuresOfForm(false, { ...form(5), season: { ...whole, matches: 5 } })).toContain('recoveries')
  })
})

describe('the better of two', () => {
  it('has more of what is good and less of what is not', () => {
    expect(betterOf('goals', 0.8, 0.5)).toBe(0)
    expect(betterOf('goalsConceded', 0.8, 0.5)).toBe(1)
    expect(betterOf('goals', 0.5, 0.5)).toBeNull()
    expect(betterOf('goals', null, 0.5)).toBeNull()
  })
})
