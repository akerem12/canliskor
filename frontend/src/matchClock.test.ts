import { describe, expect, it } from 'vitest'
import { clockOf, matchAxis, parseClock } from './matchClock'

describe('parseClock', () => {
  it('reads minutes with and without stoppage time', () => {
    expect(parseClock("57'")).toEqual({ minute: 57, added: 0 })
    expect(parseClock("45'+2'")).toEqual({ minute: 45, added: 2 })
    expect(parseClock('90+4')).toEqual({ minute: 90, added: 4 })
  })

  it('has no minute for anything else', () => {
    for (const clock of [null, '', 'HT', 'Penalties']) expect(parseClock(clock)).toBeNull()
  })
})

describe('matchAxis', () => {
  it('puts stoppage time between the halves', () => {
    const axis = matchAxis(["45'+3'", "46'", "90'+5'"])
    expect(axis.length).toBe(45 + 3 + 45 + 5)
    expect(axis.at("1'")).toBe(1)
    expect(axis.at("45'")).toBe(45)
    expect(axis.at("45'+3'")).toBe(48)
    expect(axis.at("46'")).toBe(49)
    expect(axis.at("90'+5'")).toBe(98)
    expect(axis.ticks).toEqual([{ at: 0, label: "0'" }, { at: 48, label: "45'" }, { at: 93, label: "90'" }])
  })

  it('is ninety minutes long when nothing is known', () => {
    expect(matchAxis([null]).length).toBe(90)
  })

  it('has room for extra time only once it is played', () => {
    const axis = matchAxis(["12'", "105'+1'", "118'"])
    expect(axis.length).toBe(45 + 45 + 16 + 15)
    expect(axis.at("106'")).toBe(107)
    expect(axis.ticks.map(tick => tick.label)).toEqual(["0'", "45'", "90'", "120'"])
  })

  it('knows the clock of every minute it has a place for', () => {
    const axis = matchAxis(["45'+3'", "90'+5'", "105'+1'", "120'+2'"])
    for (const clock of ["1'", "45'", "45'+1'", "45'+3'", "46'", "90'", "90'+5'", "91'", "105'+1'", "106'", "120'+2'"]) {
      expect(axis.clockAt(axis.at(clock)!)).toBe(clock)
    }
  })
})

describe('clockOf', () => {
  it('is how far a match has got while it is in play', () => {
    expect(clockOf({ status: 'Live', clock: "57'" })).toBe("57'")
    expect(clockOf({ status: 'Live', clock: null })).toBe("0'")
    expect(clockOf({ status: 'HalfTime', clock: 'HT' })).toBe("45'")
    expect(clockOf({ status: 'Finished', clock: "90'+4'" })).toBeNull()
  })
})
