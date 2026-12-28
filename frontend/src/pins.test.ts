import { describe, expect, it } from 'vitest'
import { canPin, parsePins, togglePin } from './pins'

const now = Date.parse('2026-12-28T12:00:00Z')
const pin = (id: string, kickoff = '2026-12-28T20:00:00+03:00') => ({ id, leagueCode: 'tur.1', kickoff })

describe('pinned matches', () => {
  it('can be pinned until a day after they began', () => {
    expect(canPin(pin('1', '2027-02-07T20:00:00+03:00'), now)).toBe(true)
    expect(canPin(pin('1', '2026-12-27T20:00:00+03:00'), now)).toBe(true)
    expect(canPin(pin('1', '2026-12-26T20:00:00+03:00'), now)).toBe(false)
  })

  it('are forgotten once they are long over, and so is anything damaged', () => {
    const stored = JSON.stringify([pin('1'), pin('2', '2026-12-01T20:00:00+03:00'), null, 'x', { id: '3' }, { ...pin('4'), id: 4 }, pin('5', 'soon')])
    expect(parsePins(stored, now)).toEqual([pin('1')])
    for (const broken of [null, '', '{', '{}', '"1"']) expect(parsePins(broken, now)).toEqual([])
  })

  it('are pinned and unpinned one by one, with nothing but what is needed to find them', () => {
    const one = togglePin([], { ...pin('1'), score: { home: 1, away: 0 } } as ReturnType<typeof pin>)
    expect(one).toEqual([pin('1')])
    const two = togglePin(one, pin('2'))
    expect(two.map(({ id }) => id)).toEqual(['1', '2'])
    expect(togglePin(two, pin('1'))).toEqual([pin('2')])
  })

  it('make room for a new one when there are too many', () => {
    const many = Array.from({ length: 50 }, (_, i) => pin(`${i}`))
    const more = togglePin(many, pin('new'))
    expect(more).toHaveLength(50)
    expect([more[0].id, more[49].id]).toEqual(['1', 'new'])
  })
})
