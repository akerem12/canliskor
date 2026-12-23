import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { clearFetchCache, prefetch } from '../api/useFetch'
import type { Language } from '../i18n/language'
import { dictionaries } from '../i18n/language'
import { I18nContext } from '../i18n/useI18n'
import { F1Page } from './F1Page'
import { F1DriverPage, F1TeamPage } from './F1ProfilePage'
import { F1RacePage } from './F1RacePage'
import { career, fresh, race, result, russell } from './testData'
import type { F1RaceStatus } from './types'

// The pages as HTML, with their data already in the cache: nothing is fetched while rendering on a server.

async function given(answers: Record<string, unknown>) {
  for (const [key, answer] of Object.entries(answers)) prefetch(key, () => Promise.resolve(answer))
  await new Promise(resolve => setTimeout(resolve, 0))
}

/** The text of the page, tags left out. */
function show(page: React.ReactNode, language: Language = 'en', search = '') {
  return showHtml(page, language, search).replace(/<[^>]+>/g, ' ').replace(/&#x27;/g, "'").replace(/\s+/g, ' ')
}

function showHtml(page: React.ReactNode, language: Language = 'en', search = '') {
  vi.stubGlobal('window', { location: { search } })
  return renderToStaticMarkup(
    <I18nContext.Provider value={{ language, t: dictionaries[language], setLanguage: () => {} }}>{page}</I18nContext.Provider>,
  )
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

    expect(text).toContain('1 GR George Russell Mercedes, Williams 1 0,5')
    expect(text).toContain('– GR George Reserve')
  })

  it('shows pictures in the standings, and initials for who has none', async () => {
    const image = (url: string, darkUrl: string | null = null) => ({ url, darkUrl, pageUrl: null })
    const row = { position: 1, teams: [], points: 1, wins: 0 }
    await given({
      'f1/2026/drivers': { season: 2026, rows: [{ ...row, driver: russell }, { ...row, driver: { ...russell, id: 'x', familyName: 'Zorro' } }], ...fresh },
      'f1/2026/pictures/drivers': { pictures: { russell: [image('https://pictures.test/suit.webp'), image('https://pictures.test/russell.jpg')] }, ...fresh },
      'f1/2026/constructors': { season: 2026, rows: [{ position: 1, id: 'mercedes', team: 'Mercedes', points: 1, wins: 0 }], ...fresh },
      'f1/2026/pictures/constructors': { pictures: { mercedes: [image('https://pictures.test/mercedes.png', 'https://pictures.test/white.png')] }, ...fresh },
    })

    const drivers = showHtml(season(2026), 'en', '?tab=drivers')
    expect(drivers).toContain('src="https://pictures.test/suit.webp"')
    // Only if the better one can't be loaded.
    expect(drivers).not.toContain('russell.jpg')
    expect(drivers).toContain('>GZ<')
    const teams = showHtml(season(2026), 'en', '?tab=constructors')
    expect(teams).toContain('class="f1-logo__light" src="https://pictures.test/mercedes.png"')
    expect(teams).toContain('class="f1-logo__dark" src="https://pictures.test/white.png"')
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

describe('profiles', () => {
  const picture = { url: 'https://pictures.test/1.jpg', darkUrl: null, pageUrl: 'https://pictures.test/about/1' }
  const profile = { countryCode: 'GB', pictures: [picture], career, careerMissing: false, ...fresh }
  const driver = { ...profile, driver: russell, born: '1998-02-15', died: null }

  it("shows a driver's career, titles and seasons, and credits the photo", async () => {
    await given({ 'f1/driver/russell': driver })
    const html = showHtml(<F1DriverPage id="russell" onBack={() => {}} />)
    const text = show(<F1DriverPage id="russell" onBack={() => {}} />)

    expect(html).toContain('href="https://pictures.test/about/1"')
    expect(text).toContain('George Russell United Kingdom · Born')
    expect(text).toContain('World champion 2 times: 2008, 2014')
    expect(text).toContain('106 Race wins')
    expect(text).toContain('70 Fastest laps')
    expect(text).toContain('26.3% Win rate')
    expect(text).toContain('2014 Mercedes 1 19 11 16 7 7 384')
    expect(text).not.toContain('1–2 finishes')
    expect(text).toMatch(/Jolpica-F1.*F1DB.*CC BY 4\.0/)
  })

  it('shows a constructor in Turkish, without what only drivers have', async () => {
    const totals = { ...career.totals, grandSlams: null, oneTwoFinishes: 87 }
    await given({ 'f1/team/ferrari': { ...profile, id: 'ferrari', team: 'Ferrari', career: { ...career, totals } } })
    const text = show(<F1TeamPage id="ferrari" onBack={() => {}} />, 'tr')

    expect(text).toContain('Ferrari Birleşik Krallık')
    expect(text).toContain('87 İlk iki sıra')
    expect(text).not.toContain('Grand slam')
  })

  it.each(['driver', 'team'])('has twelve figures for every %s, so the rows are full', async kind => {
    const totals = { ...career.totals, ...(kind === 'team' && { grandSlams: null, oneTwoFinishes: 0 }) }
    const answer = { ...driver, id: 'x', team: 'X', career: { ...career, totals } }
    await given({ [`f1/${kind}/x`]: answer })
    const page = kind === 'team' ? <F1TeamPage id="x" onBack={() => {}} /> : <F1DriverPage id="x" onBack={() => {}} />
    expect(showHtml(page).match(/class="profile__stat"/g)).toHaveLength(12)
  })

  it.each([[true, "The statistics aren't available right now. Try again"], [false, 'There are no statistics for this one.']])(
    'says why there are no statistics (failed: %s)',
    async (careerMissing, expected) => {
      await given({ 'f1/driver/russell': { ...driver, career: null, careerMissing } })
      expect(show(<F1DriverPage id="russell" onBack={() => {}} />)).toContain(expected)
    },
  )
})
