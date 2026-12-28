import { describe, expect, it } from 'vitest'
import type { Match, MatchEvent, MatchStat } from './api/types'
import { en } from './i18n/en'
import { tr } from './i18n/tr'
import { goalMeaning, matchSummary } from './matchSummary'
import { match } from './testMatch'

const event = (type: MatchEvent['type'], side: MatchEvent['side'], clock: string, player: string | null = null): MatchEvent =>
  ({ type, side, clock, player, relatedPlayer: null, playerId: null, relatedPlayerId: null })
const played = (home: number, away: number, status: Match['status'] = 'Finished', clock: string | null = null): Match => ({
  ...match('1', status),
  homeTeam: { id: 'h', name: 'Göztepe', shortName: 'Göztepe', logoUrl: null },
  awayTeam: { id: 'a', name: 'Kayserispor', shortName: 'Kayseri', logoUrl: null },
  score: { home, away }, clock,
})

describe('goalMeaning', () => {
  it('is told from the score after the goal', () => {
    expect(goalMeaning(1, 0)).toEqual({ kind: 'lead' })
    expect(goalMeaning(2, 2)).toEqual({ kind: 'level' })
    expect(goalMeaning(3, 1)).toEqual({ kind: 'extend', by: 2 })
    expect(goalMeaning(1, 3)).toEqual({ kind: 'reduce', by: 2 })
  })
})

describe('matchSummary', () => {
  const goals = [
    event('Goal', 'Home', "12'", 'Juan'), event('PenaltyGoal', 'Home', "45'+2'", 'Janderson'),
    event('OwnGoal', 'Away', "57'", 'Heliton'), event('Goal', 'Away', "88'", null),
  ]
  const stats: MatchStat[] = [{ type: 'Shots', home: 14, away: 9 }, { type: 'ShotsOnTarget', home: 6, away: 3 }, { type: 'Possession', home: 54.6, away: 45.4 }]

  it('tells the match in Turkish', () => {
    expect(matchSummary(played(2, 2), goals, stats, tr)).toEqual([
      'Maç bitti: Göztepe 2-2 Kayserispor.',
      'Göztepe 12. dakikada Juan ile öne geçti.',
      'Göztepe 45+2. dakikada penaltıdan Janderson ile farkı ikiye çıkardı.',
      'Kayserispor 57. dakikada rakibin kendi kalesine attığı golle (Heliton) farkı bire indirdi.',
      'Kayserispor 88. dakikada eşitliği sağladı.',
      'Şutlar 14-9, isabetli şutlar 6-3.',
      'Topla oynama %55-%45.',
    ])
  })

  it('tells it in English', () => {
    expect(matchSummary(played(2, 2), goals, stats, en)).toEqual([
      'Full time: Göztepe 2-2 Kayserispor.',
      'Göztepe went ahead on 12 minutes through Juan.',
      'Göztepe made the lead 2 goals on 45+2 minutes with a penalty by Janderson.',
      'Kayserispor cut the deficit to 1 on 57 minutes through an own goal by Heliton.',
      'Kayserispor equalised on 88 minutes.',
      'Shots 14-9, on target 6-3.',
      'Possession 55%-45%.',
    ])
  })

  it('shares the possession out to a hundred', () => {
    expect(matchSummary(played(0, 0), [], [{ type: 'Possession', home: 33.5, away: 66.5 }], en)[1]).toBe('Possession 34%-66%.')
  })

  it('leaves the goals out if they are not the score', () => {
    expect(matchSummary(played(2, 1), goals.slice(0, 2), [], tr)).toEqual(['Maç bitti: Göztepe 2-1 Kayserispor.'])
  })

  it('tells of missed penalties and red cards, the cards only if they are all there', () => {
    const events = [event('PenaltyMissed', 'Away', "30'", 'Mané'), event('RedCard', 'Home', "71'", 'Dennis')]
    expect(matchSummary(played(0, 0), events, [], tr).slice(1)).toEqual([
      'Kayserispor 30. dakikada penaltı kaçırdı (Mané).', 'Dennis (Göztepe) 71. dakikada kırmızı kart gördü.',
    ])
    expect(matchSummary(played(0, 0), events, [{ type: 'RedCards', home: 1, away: 1 }], tr)).toHaveLength(2)
  })

  it('keeps to the order in which it all happened', () => {
    const events = [event('RedCard', 'Home', "44'", 'Dennis'), event('Goal', 'Away', "49'", 'Mané'), event('PenaltyMissed', 'Home', "60'", 'Juan')]
    expect(matchSummary(played(0, 1), events, [], en).slice(1)).toEqual([
      'Dennis (Göztepe) saw a red card on 44 minutes.', 'Kayserispor went ahead on 49 minutes through Mané.', 'Göztepe missed a penalty on 60 minutes (Juan).',
    ])
  })

  it('says how far the match has got, and nothing before it or if it is not played', () => {
    expect(matchSummary(played(0, 0, 'Live', "23'"), [], [], tr)).toEqual(['Maç sürüyor (23. dakika): Göztepe 0-0 Kayserispor.'])
    expect(matchSummary(played(0, 0, 'HalfTime'), [], [], en)).toEqual(['Half time: Göztepe 0-0 Kayserispor.'])
    expect(matchSummary({ ...played(0, 0, 'Scheduled'), score: null }, [], [], tr)).toEqual([])
    expect(matchSummary(played(1, 0, 'Postponed'), [], [], tr)).toEqual([])
  })
})
