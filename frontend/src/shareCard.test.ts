import { describe, expect, it } from 'vitest'
import type { MatchEvent } from './api/types'
import { en } from './i18n/en'
import { tr } from './i18n/tr'
import { shareCardOf, wrapName } from './shareCard'
import { match, team } from './testMatch'

const goal = (clock: string, player: string, side: 'Home' | 'Away' = 'Home', type: MatchEvent['type'] = 'Goal') =>
  ({ type, clock, side, player, playerId: player, assist: null }) as unknown as MatchEvent
const cardOf = (shown: ReturnType<typeof match>, events: MatchEvent[] = [], isHidden = false, t = tr) =>
  shareCardOf(shown, 'Süper Lig', events, isHidden, 'example.org', t)

describe('the picture of a match', () => {
  it('has the score and who scored', () => {
    const card = cardOf(match('1', 'Finished'), [goal("23'", 'Mauro Icardi'), goal("67'", 'Mauro Icardi', 'Home', 'PenaltyGoal'), goal("80'", 'Edin Džeko', 'Away')])
    expect(card).toMatchObject({ league: 'Süper Lig', home: 'Galatasaray', away: 'Fenerbahçe', middle: '2 - 1', status: 'Maç sonu', site: 'example.org' })
    expect(card.homeScorers).toEqual([`M. Icardi 23', 67' ${tr.match.penaltyShort}`])
    expect(card.awayScorers).toEqual(["E. Džeko 80'"])
  })

  it('gives nothing away to whoever hides scores: not the score, not a scorer, not that it is over', () => {
    const hidden = cardOf(match('1', 'Finished'), [goal("23'", 'Mauro Icardi')], true)
    expect(hidden).toMatchObject({ middle: '19:00', status: '', homeScorers: [], awayScorers: [] })
  })

  it('says how it stands with a match that isn’t over or never began', () => {
    expect(cardOf(match('1', 'Live')).status).toBe("67'")
    expect(cardOf(match('1', 'HalfTime'), [], false, en).status).toBe(en.status.halfTime)
    expect(cardOf(match('1'))).toMatchObject({ middle: '19:00', status: '' })
    expect(cardOf(match('1', 'Scheduled', { isTimeSet: false })).middle).toBe('Saat belirsiz')
    expect(cardOf(match('1', 'Postponed')).status).toBe('Ertelendi')
  })

  it('has room for four lines of scorers', () => {
    const names = ['Ada Bir', 'Bora İki', 'Can Üç', 'Deniz Dört', 'Ege Beş', 'Fırat Altı']
    expect(cardOf(match('1', 'Finished'), names.map((name, i) => goal(`${i + 1}'`, name))).homeScorers).toEqual(["A. Bir 1'", "B. İki 2'", "C. Üç 3'", '+3'])
    expect(cardOf(match('1', 'Finished'), names.slice(0, 4).map((name, i) => goal(`${i + 1}'`, name))).homeScorers).toHaveLength(4)
  })
})

describe('wrapName', () => {
  const widthOf = (text: string) => text.length

  it('keeps a name that fits on one line', () => expect(wrapName(team('1', 'Arsenal').name, 10, widthOf)).toEqual(['Arsenal']))
  it('breaks a long one where both lines are shortest', () =>
    expect(wrapName('Brighton & Hove Albion', 14, widthOf)).toEqual(['Brighton &', 'Hove Albion']))
  it('leaves a single long word alone', () => expect(wrapName('Borussiamönchengladbach', 10, widthOf)).toEqual(['Borussiamönchengladbach']))
})
