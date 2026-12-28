import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AccountDataContext, guestData } from '../account/useAccountData'
import type { AccountChange } from '../account/accountData'
import { nothingYet } from '../account/accountData'
import type { AlertsContextValue } from '../alerts/useAlerts'
import { AlertsContext } from '../alerts/useAlerts'
import type { PlayersAnswer } from '../api/types'
import type { Language } from '../i18n/language'
import { dictionaries } from '../i18n/language'
import { I18nContext } from '../i18n/useI18n'
import { PlayerProfileContext } from '../players/usePlayerProfile'
import { stubDevice } from '../testDevice'
import { FavoriteButton } from './FavoriteButton'
import type { Favorites } from './favorites'
import { noFavorites, parseFavorites, StorageKey } from './favorites'
import { FavoritesPage } from './FavoritesPage'
import { FavoritesProvider } from './FavoritesProvider'
import type { FavoritePlayer } from './followedPlayers'
import { allAlerts, MaxPlayers } from './followedPlayers'
import type { FavoritesContextValue } from './useFavorites'
import { FavoritesContext, useFavorites } from './useFavorites'
import { forgetPlayers, loadPlayers } from './usePlayerDetails'

const nothing = () => {}
const alerts: AlertsContextValue = {
  permission: 'granted', askPermission: async () => 'granted', isAlertOn: () => false, isFavoriteMatch: () => false, isMuted: () => false, toggleMatch: async () => 'granted',
}
const team = (id: string, name: string) => ({ id, name, shortName: name, logoUrl: null })
const player = (playerId: string, set: Partial<FavoritePlayer> = {}): FavoritePlayer =>
  ({ playerId, leagueCode: 'tur.1', name: `Player ${playerId}`, team: team('1895', 'Besiktas'), alerts: allAlerts, muted: false, ...set })

function page(favorites: Partial<Favorites>, { language = 'tr', at = '?tab=players', permission = 'granted' }: {
  language?: Language; at?: string; permission?: AlertsContextValue['permission']
} = {}) {
  stubDevice()
  vi.stubGlobal('location', { search: at, href: `https://x.test/${at}` })
  vi.stubGlobal('window', Object.assign(globalThis.window ?? {}, { location: { search: at, href: `https://x.test/${at}` } }))
  const value: FavoritesContextValue = {
    favorites: { ...noFavorites, ...favorites }, status: 'ready', toggleTeam: nothing, toggleLeague: nothing, togglePlayer: nothing, choosePlayers: nothing,
  }
  return renderToStaticMarkup(
    <I18nContext.Provider value={{ language, t: dictionaries[language], setLanguage: nothing }}>
      <FavoritesContext.Provider value={value}>
        <PlayerProfileContext.Provider value={nothing}>
          <AlertsContext.Provider value={{ ...alerts, permission }}><FavoritesPage onNavigate={nothing} onSearch={nothing} /></AlertsContext.Provider>
        </PlayerProfileContext.Provider>
      </FavoritesContext.Provider>
    </I18nContext.Provider>,
  )
}

const know = (answer: PlayersAnswer) => loadPlayers(answer.players.map(p => ({ playerId: p.playerId, leagueCode: 'tur.1' })), new AbortController().signal, nothing, async () => answer)

beforeEach(forgetPlayers)
afterEach(() => vi.unstubAllGlobals())

describe('the tab with the players', () => {
  it('explains how to follow somebody when there is nobody', () => {
    const shown = page({})
    expect(shown).toContain('Henüz takip ettiğiniz bir oyuncu yok.')
    expect(shown).toContain('yıldıza dokunun')
  })

  it('is what somebody sees first who only follows players', () => {
    expect(page({ players: [player('9')] }, { at: '' })).toContain('id="favorites-panel-players"')
    expect(page({ players: [player('9')], leagues: [{ code: 'tur.1', name: 'x' }] }, { at: '' })).toContain('id="favorites-panel-matches"')
    expect(page({}, { at: '' })).toContain('id="favorites-panel-matches"')
  })

  it('shows the present club once it is known, and the last one known before', async () => {
    const before = page({ players: [player('9')] })
    expect(before).toContain('Besiktas')

    await know({ players: [{ playerId: '9', name: 'Mauro Icardi', jersey: '9', position: 'Forward', team: team('436', 'Fenerbahce') }], ratings: true })
    const after = page({ players: [player('9')] })
    expect(after).toContain('Mauro Icardi')
    expect(after).toContain('Fenerbahçe')
    expect(after).not.toContain('Besiktas')

    forgetPlayers()
    await know({ players: [{ playerId: '9', name: 'Mauro Icardi', jersey: null, position: null, team: null }], ratings: true })
    expect(page({ players: [player('9')] }, { language: 'en' })).toContain('No club known')
  })

  it('says of each what is on, and marks who is muted', () => {
    const shown = page({ players: [player('9'), player('10', { alerts: ['goal', 'card'] }), player('11', { alerts: [] }), player('12', { muted: true })] })
    for (const words of ['hepsi açık', '9 bildirimden 2 tanesi açık', 'hiçbiri seçili değil', 'sessizde']) expect(shown).toContain(words)
    expect(shown.match(/aria-label="Player \d+ bildirimleri yeniden açılsın"/g)).toHaveLength(2)
  })

  it('counts players among what notifications are asked for', () => {
    expect(page({ players: [player('9')] }, { permission: 'default' })).toContain('takip ettiğiniz oyunculardan')
    expect(page({ players: [player('9', { muted: true })] }, { permission: 'default' })).not.toContain('takip ettiğiniz oyunculardan')
  })
})

describe('following a player', () => {
  function Take({ give }: { give: (value: FavoritesContextValue) => void }) {
    give(useFavorites())
    return <FavoriteButton player={{ playerId: '9', leagueCode: 'tur.1', name: 'Icardi', team: null }} />
  }
  /** Has the actions as the page would use them. */
  function actions(data: Partial<typeof guestData> = {}, language: Language = 'tr') {
    const given: FavoritesContextValue[] = []
    const shown = renderToStaticMarkup(
      <I18nContext.Provider value={{ language, t: dictionaries[language], setLanguage: nothing }}>
        <AccountDataContext.Provider value={{ ...guestData, ...data }}><FavoritesProvider><Take give={value => given.push(value)} /></FavoritesProvider></AccountDataContext.Provider>
      </I18nContext.Provider>,
    )
    return { ...given[0], shown }
  }
  const kept = (device: Map<string, string>) => parseFavorites(device.get(StorageKey) ?? null).players

  it('is kept on this device without an account, with the club as the data source spells it', () => {
    const device = stubDevice()
    actions().togglePlayer({ playerId: '9', leagueCode: 'tur.1', name: 'Icardi', team: team('436', 'Fenerbahçe') })
    expect(kept(device)).toEqual([{ ...player('9'), name: 'Icardi', team: team('436', 'Fenerbahce') }])
    expect(actions().shown).toContain('aria-label="Icardi takipten çıkarılsın"')

    actions().choosePlayers(['9'], { alerts: ['goal'] })
    actions().choosePlayers(['9'], { muted: true })
    expect(kept(device)[0]).toMatchObject({ alerts: ['goal'], muted: true })

    actions().togglePlayer({ playerId: '9', leagueCode: 'eng.1', name: 'Icardi', team: null })
    expect(kept(device)).toEqual([])
    expect(actions().shown).toContain('aria-label="Icardi takip edilsin"')
  })

  it('stops at as many as the server takes', () => {
    const device = stubDevice()
    device.set(StorageKey, JSON.stringify({ players: Array.from({ length: MaxPlayers }, (_, i) => player(`${i + 100}`)) }))
    actions().togglePlayer(player('9'))
    expect(kept(device)).toHaveLength(MaxPlayers)
    actions().togglePlayer(player('100'))
    expect(kept(device)).toHaveLength(MaxPlayers - 1)
  })

  it('goes to the account while somebody is signed in, and nothing to the device', () => {
    const device = stubDevice()
    const changes: AccountChange[] = []
    const data = { ...nothingYet, favorites: { ...noFavorites, players: [player('9', { alerts: ['goal'] }), player('10')] } }
    const { togglePlayer, choosePlayers } = actions({ mode: 'account', owner: 'a', data, change: change => void changes.push(change) })

    togglePlayer(player('9'))
    togglePlayer(player('11'))
    choosePlayers(['9', '10', '404'], { muted: true })

    expect(changes.map(change => change.kind === 'player' && [change.player.playerId, change.on, change.player.alerts.length, change.player.muted]))
      .toEqual([['9', false, 1, false], ['11', true, 9, false], ['9', true, 1, true], ['10', true, 9, true]])
    expect(device.size).toBe(0)
  })
})
