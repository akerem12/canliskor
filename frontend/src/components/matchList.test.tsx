import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { AlertsContextValue } from '../alerts/useAlerts'
import { AlertsContext } from '../alerts/useAlerts'
import type { Match, MatchEvent } from '../api/types'
import type { Favorites } from '../favorites/favorites'
import { noFavorites } from '../favorites/favorites'
import { FavoritesContext } from '../favorites/useFavorites'
import type { Language } from '../i18n/language'
import { dictionaries } from '../i18n/language'
import { I18nContext } from '../i18n/useI18n'
import { PlayerProfileContext } from '../players/usePlayerProfile'
import { useQuickMatch } from '../quick/useQuickMatch'
import { league, match, team } from '../testMatch'
import { stubDevice } from '../testDevice'
import { ConnectionNotice } from './ConnectionBadge'
import { LeagueSection } from './LeagueSection'
import { MatchHero } from './MatchHero'
import { Moments } from './MatchEvents'
import { MatchRow } from './MatchRow'
import { StatBars } from './MatchStats'

const allowed: AlertsContextValue = {
  permission: 'granted', askPermission: async () => {}, isAlertOn: () => false, isFavoriteMatch: () => false, isMuted: () => false,
  toggleMatch: async () => 'granted',
}
const nothing = () => {}

function show(content: React.ReactNode, { language = 'tr', alerts = {}, favorites = noFavorites }: {
  language?: Language
  alerts?: Partial<AlertsContextValue>
  favorites?: Favorites
} = {}) {
  stubDevice()
  return renderToStaticMarkup(
    <I18nContext.Provider value={{ language, t: dictionaries[language], setLanguage: nothing }}>
      <FavoritesContext.Provider value={{ favorites, status: 'ready', toggleTeam: nothing, toggleLeague: nothing }}>
        <PlayerProfileContext.Provider value={nothing}>
          <AlertsContext.Provider value={{ ...allowed, ...alerts }}>{content}</AlertsContext.Provider>
        </PlayerProfileContext.Provider>
      </FavoritesContext.Provider>
    </I18nContext.Provider>,
  )
}
const row = (shown: Match, props: Partial<React.ComponentProps<typeof MatchRow>> = {}) =>
  <MatchRow match={shown} justScored={false} showOdds={false} onSelect={nothing} {...props} />
/** What there is to read, without the pictures and the marks. */
const words = (markup: string) => markup.replace(/<[^>]+>/g, ' ').replace(/\s+/g, ' ').trim()
const odds = { home: 1.5, draw: 4, away: 6, favorite: 'Home' } as Match['odds']

afterEach(() => vi.unstubAllGlobals())

describe('a row of the list', () => {
  it('shows the minute and the score of a live match, also in added time and with two figures', () => {
    const live = show(row(match('1', 'Live', { clock: "90'+11'", score: { home: 10, away: 11 } })))
    expect(live).toContain('row--live')
    expect(words(live)).toContain('90&#x27;+11&#x27;')
    expect(live).toMatch(/match__goals--home"[^>]*>10</)
    expect(live).toMatch(/match__goals--away"[^>]*>11</)
  })

  it('never makes up a score for a match that has none', () => {
    for (const status of ['Scheduled', 'Postponed', 'Cancelled'] as const) expect(show(row(match('1', status)))).not.toContain('match__goals')
    expect(words(show(row(match('1'))))).toContain('19:00')
  })

  it('says in words how it stands with the others', () => {
    expect(words(show(row(match('1', 'HalfTime'))))).toContain('İY')
    expect(words(show(row(match('1', 'Finished'))))).toContain('MS')
    expect(words(show(row(match('1', 'Postponed'))))).toContain('Ertelendi')
    expect(words(show(row(match('1', 'Cancelled')), { language: 'en' }))).toContain('Cancelled')
  })

  it('has the match and its bell side by side, never one button in the other', () => {
    const buttons = show(row(match('1', 'Live'))).match(/<\/?button/g)
    expect(buttons).toEqual(['<button', '</button', '<button', '</button'])
  })

  it('marks the one that is shown beside the list', () => {
    expect(show(row(match('1', 'Live'), { selected: true }))).toMatch(/row--selected.*aria-current="true"/)
    expect(show(row(match('1', 'Live')))).not.toContain('aria-current')
  })

  it('keeps the whole name of a long team at hand, and draws a shield where there is no crest', () => {
    const name = 'Borussia Verein für Leibesübungen Mönchengladbach'
    const long = show(row(match('1', 'Scheduled', { homeTeam: team('h', name, { shortName: "M'gladbach" }) })))
    expect(long).toContain(`title="${name}"`)
    expect(long).toContain('gladbach</span>')
    expect(long).toContain('logo--none')
  })

  it('has odds only before kick-off, and only if they are wanted', () => {
    expect(show(row(match('1', 'Scheduled', { odds }), { showOdds: true }))).toContain('match__odds')
    expect(show(row(match('1', 'Scheduled', { odds })))).not.toContain('match__odds')
    expect(show(row(match('1', 'Live', { odds }), { showOdds: true }))).not.toContain('match__odds')
  })
})

describe('the bell of a match', () => {
  const live = match('1', 'Live')

  it('says what a press does: following one match, or muting one of a favourite', () => {
    const { alerts } = dictionaries.en
    const bell = (state: Partial<AlertsContextValue>) => show(row(live), { language: 'en', alerts: state })
    expect(bell({})).toContain(`title="${alerts.start}"`)
    expect(bell({ isAlertOn: () => true })).toMatch(/bell--on" aria-pressed="true"/)
    expect(bell({ isAlertOn: () => true })).toContain(`title="${alerts.stop}"`)
    expect(bell({ isAlertOn: () => true, isFavoriteMatch: () => true })).toContain(`title="${alerts.mute}"`)
    expect(bell({ isFavoriteMatch: () => true, isMuted: () => true })).toContain(`title="${alerts.unmute}"`)
  })

  it('does not look switched on where notifications are refused, and says why', () => {
    const refused = show(row(live), { alerts: { permission: 'denied' } })
    expect(refused).toContain('aria-pressed="false"')
    expect(refused).toContain('engellenmiş')
    // Still to be pressed: on a phone that is the only way to be told.
    expect(refused).not.toContain('disabled')
  })

  it('is gone once the match is', () => {
    for (const status of ['Finished', 'Postponed', 'Cancelled'] as const) expect(show(row(match('1', status)))).not.toContain('iconbutton')
  })
})

describe('a league of the list', () => {
  const section = (collapsed: boolean) => show(
    <LeagueSection league={{ ...league('tur.1', match('1', 'Live')), name: 'Süper Lig' }} recentGoals={new Set()} showOdds={false} selectedId={null} collapsed={collapsed} onToggle={nothing} onSelect={nothing} onNavigate={nothing} />,
  )

  it('names itself, its country and its two other buttons', () => {
    const open = section(false)
    expect(words(open)).toContain('Süper Lig Türkiye')
    expect(open).toContain('aria-expanded="true"')
    expect(open).toContain('aria-label="Süper Lig: puan durumu"')
    expect(open).toContain('data-match="1"')
  })

  it('keeps its head when it is closed', () => {
    expect(section(true)).toContain('aria-expanded="false"')
    expect(section(true)).not.toContain('data-match')
  })
})

describe('the match beside the list', () => {
  function Suggested({ favorites, enabled = true }: { favorites: Favorites; enabled?: boolean }) {
    const day = [league('eng.1', match('2', 'Live')), league('tur.1', match('3', 'Live'))]
    const { selected, isPicked, isListed } = useQuickMatch(day, '2026-12-26', true, favorites, enabled)
    return JSON.stringify([selected?.matchId ?? null, isPicked, isListed])
  }

  it('is suggested without counting as chosen, so it is not followed live', () => {
    const teams = [{ leagueCode: 'tur.1', teamId: '3h', name: 'x', logoUrl: null }]
    expect(words(show(<Suggested favorites={noFavorites} />))).toBe('[&quot;2&quot;,false,true]')
    expect(words(show(<Suggested favorites={{ teams, leagues: [] }} />))).toBe('[&quot;3&quot;,false,true]')
  })

  it('is not even suggested where there is no room for it', () => {
    expect(words(show(<Suggested favorites={noFavorites} enabled={false} />))).toBe('[null,false,false]')
  })

  it('shows the time instead of a score before kick-off, and a stadium only if one is known', () => {
    const before = show(<MatchHero match={match('1')} leagueName="Süper Lig" />)
    expect(before).toContain('stadium__score--time">19:00<')
    expect(words(before)).not.toContain('Stadyum')
    expect(words(show(<MatchHero match={match('1', 'HalfTime')} leagueName="Süper Lig" venue="RAMS Park" />))).toMatch(/2 - 1 Devre arası.*Stadyum: RAMS Park/)
  })

  it('tells goals and cards from the latest to the first, with the score each goal made', () => {
    const event = (type: MatchEvent['type'], clock: string, side: MatchEvent['side'], player: string) => ({ type, clock, side, player, playerId: null }) as MatchEvent
    const told = words(show(<Moments match={match('1', 'Live')} events={[event('Goal', "18'", 'Home', 'Mauro Icardi'), event('YellowCard', "30'", 'Away', 'Fred'), event('PenaltyGoal', "50'", 'Away', 'Edin Dzeko')]} />, { language: 'en' }))
    expect(told).toMatch(/50.*Dzeko.*Penalty.*1 to 1.*30.*Fred.*Yellow card.*18.*Icardi.*1 to 0/)
    expect(words(show(<Moments match={match('1', 'Live')} events={[]} />))).toBe('Henüz gol ya da kart yok.')
  })

  it('draws no bar where both sides have nothing', () => {
    const bars = show(<StatBars stats={[{ type: 'Possession', home: 58.4, away: 41.6 }, { type: 'Shots', home: 0, away: 0 }]} />)
    expect(words(bars)).toBe('Topla oynama %58,4 %41,6 Şut 0 0')
    expect(bars.match(/bars__home/g)).toHaveLength(1)
    expect(bars).not.toContain('NaN')
  })
})

describe('the line about the connection', () => {
  const line = (status: React.ComponentProps<typeof ConnectionNotice>['status']) => words(show(<ConnectionNotice status={status} asOf="2026-12-26T16:05:00Z" />))

  it('says how current the scores are while they are not live', () => {
    expect(line('offline')).toContain('skorlar 19:05 itibarıyla')
    expect(line('reconnecting')).toContain('19:05')
  })

  it('says nothing while all is well or only starting', () => {
    expect(line('live')).toBe('')
    expect(line('connecting')).toBe('')
  })
})
