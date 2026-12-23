import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { clearFetchCache, prefetch } from '../api/useFetch'
import type { Language } from '../i18n/language'
import { dictionaries } from '../i18n/language'
import { I18nContext } from '../i18n/useI18n'
import { F1Page } from './F1Page'
import { F1RacePage } from './F1RacePage'
import { fresh, race, result, russell } from './testData'
import type { F1RaceStatus } from './types'

// The pages as HTML, with their data already in the cache: nothing is fetched while rendering on a server.

async function given(answers: Record<string, unknown>) {
  for (const [key, answer] of Object.entries(answers)) prefetch(key, () => Promise.resolve(answer))
  await new Promise(resolve => setTimeout(resolve, 0))
}

/** The text of the page, tags left out. */
function show(page: React.ReactNode, language: Language = 'en', search = '') {
  vi.stubGlobal('window', { location: { search } })
  const html = renderToStaticMarkup(
    <I18nContext.Provider value={{ language, t: dictionaries[language], setLanguage: () => {} }}>{page}</I18nContext.Provider>,
  )
  return html.replace(/<[^>]+>/g, ' ').replace(/&#x27;/g, "'").replace(/\s+/g, ' ')
}

const season = (number?: number) => <F1Page season={number} onNavigate={() => {}} />
const racePage = <F1RacePage season={2026} round={1} onNavigate={() => {}} onBack={() => {}} />
const seasons = { seasons: [2026, 2025, 1950], ...fresh }

beforeEach(clearFetchCache)
afterEach(() => vi.unstubAllGlobals())

describe('F1Page', () => {
  it('opens the latest season, with its next race and the winners so far', async () => {
    await given({
      'f1/seasons': seasons,
      'f1/2026/races': {
        season: 2026,
        races: [race(1, 'Finished', { winners: [{ driver: russell, team: 'Mercedes' }] }), race(2, 'Upcoming', { raceName: 'Chinese Grand Prix' })],
        ...fresh,
      },
    })
    const text = show(season())

    expect(text).toContain('Next race Chinese Grand Prix')
    expect(text).toContain('Winner Russell')
    expect(text).not.toContain("can't be reached")
  })

  it('names both drivers who shared a win', async () => {
    const fangio = { id: 'fangio', givenName: 'Juan', familyName: 'Fangio', abbreviation: null }
    await given({
      'f1/1951/races': {
        season: 1951,
        races: [race(4, 'Finished', { winners: [{ driver: fangio, team: null }, { driver: russell, team: null }] })],
        ...fresh,
      },
    })
    expect(show(season(1951))).toContain('Fangio / Russell')
  })

  it('says when it shows the last known data', async () => {
    await given({ 'f1/2026/races': { season: 2026, races: [race(1, 'Finished')], ...fresh, outdated: true } })
    expect(show(season(2026))).toMatch(/can't be reached.*24 Dec, 13:00/)
  })

  it('shows the drivers with their teams, also those without a place', async () => {
    await given({
      'f1/2026/drivers': {
        season: 2026,
        rows: [
          { position: 1, driver: russell, teams: ['Mercedes', 'Williams'], points: 0.5, wins: 1 },
          { position: null, driver: { ...russell, id: 'x', familyName: 'Reserve' }, teams: [], points: 0, wins: 0 },
        ],
        ...fresh,
      },
    })
    const text = show(season(2026), 'tr', '?view=f1&tab=drivers')

    expect(text).toContain('1 George Russell Mercedes, Williams 1 0,5')
    expect(text).toContain('– George Reserve')
  })

  it("explains why there is no constructors' table before 1958", async () => {
    await given({ 'f1/1957/constructors': { season: 1957, rows: [], ...fresh } })
    expect(show(season(1957), 'en', '?tab=constructors')).toContain("The constructors' championship began in 1958.")
  })

  it('names the source and its licence, as the licence asks', () => {
    expect(show(season(2026))).toMatch(/Jolpica-F1.*CC BY-NC-SA 4\.0/)
  })
})

describe('F1RacePage', () => {
  it('shows the result, and the race in Turkish', async () => {
    await given({
      'f1/2026/1': {
        season: 2026,
        race: race(1, 'Finished'),
        results: [result({ fastestLap: true }), result({ position: 2, outcome: 'Retired', time: null, reason: 'Engine', points: 0 })],
        ...fresh,
      },
    })
    const text = show(racePage, 'tr')

    expect(text).toContain("Avustralya Grand Prix'si")
    expect(text).toContain('Melbourne, Avustralya')
    expect(text).toContain('1 George Russell EHT Mercedes 1 58 1:23:06.801 25')
    expect(text).toContain('Yarış dışı · Engine')
    expect(text).not.toContain('Sprint sonucu')
  })

  it('asks for the sprint only if the weekend has one', async () => {
    await given({
      'f1/2026/1': {
        season: 2026,
        race: race(1, 'Finished', { sessions: [{ type: 'Sprint', date: '2026-03-07', start: null }] }),
        results: [result()],
        ...fresh,
      },
    })
    expect(show(racePage)).toContain('Sprint result')
  })

  it.each<[F1RaceStatus, string]>([
    ['Upcoming', 'Not run yet.'],
    ['InProgress', 'Under way.'],
    ['Finished', "The result isn't in yet."],
  ])('says why there is no result: %s', async (status, expected) => {
    await given({ 'f1/2026/1': { season: 2026, race: race(1, status), results: [], ...fresh } })
    expect(show(racePage)).toContain(expected)
  })
})
