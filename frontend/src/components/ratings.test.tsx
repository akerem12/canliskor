import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { LineupPlayer, MatchLineups, MatchRatings, PlayerRating, PlayerStats } from '../api/types'
import type { Language } from '../i18n/language'
import { dictionaries } from '../i18n/language'
import { I18nContext } from '../i18n/useI18n'
import { PlayerProfileContext } from '../players/usePlayerProfile'
import { stubDevice } from '../testDevice'
import { match } from '../testMatch'
import { Lineups } from './Lineups'
import { PlayerRatingCard } from './Ratings'

const show = (content: React.ReactNode, language: Language = 'tr') => {
  stubDevice()
  return renderToStaticMarkup(
    <I18nContext.Provider value={{ language, t: dictionaries[language], setLanguage: () => {} }}>
      <PlayerProfileContext.Provider value={() => {}}>{content}</PlayerProfileContext.Provider>
    </I18nContext.Provider>,
  )
}
/** What a screen reader has to read, in one line. */
const spoken = (markup: string) =>
  markup.replace(/<(\w+)[^>]*aria-hidden="true"[^>]*>[^<]*<\/\1>/g, ' ').replace(/<[^>]+>/g, ' ').replace(/&#x27;/g, "'").replace(/\s+/g, ' ').trim()

const stats: PlayerStats = {
  goals: 0, assists: 0, shots: 0, shotsOnTarget: 0, foulsCommitted: 0, foulsSuffered: 0, offsides: 0, yellowCards: 0, redCards: 0, ownGoals: 0, saves: 0, goalsConceded: 0,
}
const player = (id: string, name: string, overrides: Partial<LineupPlayer> = {}): LineupPlayer => ({
  id, name, shortName: name, jersey: id, position: 'Midfielder', cameOnAt: null, wentOffAt: null, sentOffAt: null, minutesPlayed: 67, stats, ...overrides,
})
const lineups: MatchLineups = {
  home: { formation: '4-4-2', shirtColor: null, rows: [[player('1', 'Çağlayan')], [player('10', 'Öztürk')]], bench: [player('17', 'Şahin', { cameOnAt: "46'" })] },
  away: { formation: '4-4-2', shirtColor: null, rows: [[player('21', 'Örnek')]], bench: [player('22', 'Yedek', { position: null, minutesPlayed: null })] },
}

const given = (value: number, history: PlayerRating['history'] = []): PlayerRating => ({ value, history, parts: null })
const theirs = (overrides: Partial<MatchRatings> = {}): MatchRatings => ({
  source: 'ApiFootball', version: null, updatedUtc: '2026-12-27T17:05:00Z', isFinal: false, bestPlayerId: null,
  players: { 1: given(6.4), 10: given(8.2), 17: given(7) }, ...overrides,
})
const ours = (players: MatchRatings['players']) => theirs({ source: 'CanliSkor', version: '1', players })

afterEach(() => vi.unstubAllGlobals())

describe('ratings in the line-ups', () => {
  it('leave no trace while there are none', () => {
    const markup = show(<Lineups lineups={lineups} match={match('1', 'Live')} ratings={null} />)
    expect(markup).not.toMatch(/rating|puan/i)
  })

  it('are a number with a colour on the pitch and on the bench, for whoever has one', () => {
    const markup = show(<Lineups lineups={lineups} match={match('1', 'Live')} ratings={theirs()} />)
    expect(markup.match(/class="rating /g)).toHaveLength(3)
    expect(markup).toMatch(/rating--fair player__rating"><span class="visually-hidden">puan 6,4</)
    expect(markup).toMatch(/rating--top player__rating"><span class="visually-hidden">puan 8,2</)
    expect(markup).toMatch(/rating--good"><span class="visually-hidden">puan 7,0</)
    expect(spoken(markup)).toContain('Örnek')
  })

  it('say whose they are, how old, and whether they may still change', () => {
    const live = spoken(show(<Lineups lineups={lineups} match={match('1', 'Live')} ratings={theirs()} />))
    expect(live).toContain('Oyuncu puanları: API-Football · geçici · güncellendi 20:05')
    const over = spoken(show(<Lineups lineups={lineups} match={match('1', 'Finished')} ratings={theirs({ isFinal: true })} />, 'en'))
    expect(over).toContain('Player ratings: API-Football · final · updated 20:05')
  })

  it('name the man of the match, and mark him on the pitch', () => {
    const markup = show(<Lineups lineups={lineups} match={match('1', 'Finished')} ratings={theirs({ bestPlayerId: '10' })} />)
    expect(markup).toMatch(/<button class="best-player">.*Maçın oyuncusu.*Öztürk.*8,2/)
    expect(markup.match(/Maçın oyuncusu, puan 8,2/g)).toHaveLength(1)
  })

  it('of our own without a single number only show in the sheets', () => {
    const markup = show(<Lineups lineups={lineups} match={match('1', 'Live')} ratings={ours({ 10: { value: null, history: [], parts: [{ kind: 'Goals', value: 1.1 }] } })} />)
    expect(markup).not.toMatch(/rating|puan/i)
  })
})

describe('the rating in a player’s sheet', () => {
  it('shows how it moved, also in words', () => {
    const markup = show(<PlayerRatingCard ratings={theirs()} rating={given(7.4, [[12, 6.6], [57, 7.4]])} isBest={false} />, 'en')
    expect(markup).toContain('role="img" aria-label="12&#x27; 6.6, 57&#x27; 7.4"')
    expect(spoken(markup)).toContain('Given by API-Football, not calculated by CanlıSkor.')
    // Nobody knows what theirs is made of, so nothing is said about it.
    expect(spoken(markup)).not.toContain('What it is made of')
  })

  it('draws no history out of a single value', () => {
    expect(show(<PlayerRatingCard ratings={theirs()} rating={given(7.4, [[12, 7.4]])} isBest={false} />)).not.toContain('<svg')
  })

  it('adds up for our own, which is called experimental', () => {
    const rating: PlayerRating = { value: 7, history: [], parts: [{ kind: 'Goals', value: 1.1 }, { kind: 'GoalsConceded', value: -0.08 }] }
    const text = spoken(show(<PlayerRatingCard ratings={ours({})} rating={rating} isBest />))
    expect(text).toContain('Herkesin başlangıcı 6,0 Gol ve asist +1,10 Takımın yediği goller -0,08')
    expect(text).toContain('Kaynak: CanlıSkor Rating v1 · deneysel · geçici')
    expect(text).toContain('Maçın oyuncusu')
  })

  it('has no number without enough data, only what goals and cards would count', () => {
    const rating: PlayerRating = { value: null, history: [], parts: [{ kind: 'Goals', value: 1.1 }] }
    const markup = show(<PlayerRatingCard ratings={ours({})} rating={rating} isBest={false} />)
    expect(markup).not.toContain('class="rating ')
    expect(spoken(markup)).toBe('Maç puanı Puan için yeterli veri yok. Gol ve kartların katkısı Gol ve asist +1,10')
  })

  it('says so if the source has none for the player', () => {
    expect(spoken(show(<PlayerRatingCard ratings={theirs()} rating={undefined} isBest={false} />))).toBe('Maç puanı Bu oyuncu için puan yok.')
  })
})
