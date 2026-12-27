import { describe, expect, it } from 'vitest'
import { countLive, filterLeagues } from './matchFilter'
import type { MatchFilter } from './matchFilter'
import { league, match } from './testMatch'

const day = [
  league('tur.1', match('live', 'Live'), match('later'), match('over', 'Finished')),
  league('eng.1', match('break', 'HalfTime'), match('off', 'Postponed')),
  league('esp.1', match('gone', 'Cancelled')),
]
const shown = (filter: MatchFilter) => filterLeagues(day, filter).map(l => [l.code, ...l.matches.map(m => m.id)].join(' '))

describe('the filters over the list', () => {
  it('shows everything as it is', () => {
    expect(filterLeagues(day, 'all')).toBe(day)
  })

  it('counts half-time as live', () => {
    expect(shown('live')).toEqual(['tur.1 live', 'eng.1 break'])
    expect(countLive(day)).toBe(2)
  })

  it('has a postponed or cancelled match neither among those to come nor among those that are over', () => {
    expect(shown('upcoming')).toEqual(['tur.1 later'])
    expect(shown('finished')).toEqual(['tur.1 over'])
  })

  it('leaves a league that keeps all its matches as it is, so it is not drawn again', () => {
    const only = league('ita.1', match('x', 'Live'))
    expect(filterLeagues([only], 'live')[0]).toBe(only)
  })

  it('is empty on a day without a match that passes', () => {
    expect(filterLeagues([league('tur.1', match('later'))], 'live')).toEqual([])
    expect(countLive([])).toBe(0)
  })
})
