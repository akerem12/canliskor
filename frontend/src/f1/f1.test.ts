import { describe, expect, it } from 'vitest'
import { en } from '../i18n/en'
import { raceNameTr, countryNameTr } from '../i18n/names'
import { tr } from '../i18n/tr'
import { formatPoints, formatStart, isPhoto, nextRace, resultText } from './f1'
import { race, result } from './testData'

describe('nextRace', () => {
  it('is the one in progress, else the first to come', () => {
    const races = [race(1, 'Finished'), race(2, 'InProgress'), race(3, 'Upcoming')]
    expect(nextRace(races)?.round).toBe(2)
    expect(nextRace([races[0], races[2]])?.round).toBe(3)
  })

  it('is none once the season is over, or before its calendar is out', () => {
    expect(nextRace([race(1, 'Finished')])).toBeNull()
    expect(nextRace([])).toBeNull()
  })
})

describe('resultText', () => {
  it('is the time, the gap or the laps behind for those who finished', () => {
    expect(resultText(result({ time: '+2.974' }), en)).toBe('+2.974')
    expect(resultText(result({ time: null, lapsBehind: 1 }), en)).toBe('+1 lap')
    expect(resultText(result({ time: null, lapsBehind: 2 }), en)).toBe('+2 laps')
    expect(resultText(result({ time: null, lapsBehind: 2 }), tr)).toBe('+2 tur')
    expect(resultText(result({ time: null, lapsBehind: null }), en)).toBe('–')
  })

  it('says what happened to those who did not', () => {
    expect(resultText(result({ outcome: 'Retired', time: null, reason: 'Engine' }), en)).toBe('Retired · Engine')
    expect(resultText(result({ outcome: 'DidNotStart', time: null }), tr)).toBe('Başlamadı')
  })
})

describe('formats', () => {
  it('writes shares of a point the way the language does', () => {
    expect(formatPoints(0.14, en)).toBe('0.14')
    expect(formatPoints(0.14, tr)).toBe('0,14')
    expect(formatPoints(25, en)).toBe('25')
  })

  it('gives the Istanbul time, or the day alone for old races', () => {
    expect(formatStart({ date: '2026-03-08', start: '2026-03-08T07:00:00+03:00' }, en)).toMatch(/8 Mar.*07:00/)
    expect(formatStart({ date: '1950-05-13', start: null }, en)).toBe('13 May 1950')
  })
})

describe('Turkish names', () => {
  it('names races after the country or city in Turkish', () => {
    expect(raceNameTr('Australian Grand Prix')).toBe("Avustralya Grand Prix'si")
    expect(raceNameTr('Miami Grand Prix')).toBe("Miami Grand Prix'si")
    expect(raceNameTr('Indianapolis 500')).toBe('Indianapolis 500')
  })

  it("knows the source's short country names", () => {
    expect(countryNameTr('UK')).toBe('Birleşik Krallık')
    expect(countryNameTr('UAE')).toBe('Birleşik Arap Emirlikleri')
    expect(countryNameTr('Korea')).toBe('Güney Kore')
  })
})

describe('isPhoto', () => {
  it.each([
    ['https://pictures.test/330px-Senna_Brands_1986.jpg', true],
    ['https://pictures.test/330px-Vanwall_logo.jpg', false],
    ['https://pictures.test/330px-Osella.svg.png', false],
  ])('%s: %s', (url, expected) => expect(isPhoto(url)).toBe(expected))
})
