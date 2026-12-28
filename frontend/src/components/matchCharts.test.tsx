import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { MatchAction, MatchAnalysis, MatchDetail, MatchEvent, Standings, StandingsRow } from '../api/types'
import { FavoritesProvider } from '../favorites/FavoritesProvider'
import type { Language } from '../i18n/language'
import { dictionaries } from '../i18n/language'
import { I18nContext } from '../i18n/useI18n'
import { withLive } from '../liveStandings'
import { PlayerProfileContext } from '../players/usePlayerProfile'
import { stubDevice } from '../testDevice'
import { match, team } from '../testMatch'
import { Charts } from './MatchCharts'
import { MatchSummary } from './MatchSummary'
import { StandingsTable } from './StandingsTable'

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

const action = (type: MatchAction['type'], side: MatchAction['side'], clock: string, more: Partial<MatchAction> = {}): MatchAction => ({
  type, side, clock, player: null, playerId: null, x: null, y: null, isPenalty: false, expectedGoals: null, ...more,
})
const goal: MatchEvent = { type: 'Goal', side: 'Home', clock: "21'", player: 'Icardi', relatedPlayer: null, playerId: null, relatedPlayerId: null }
const analysis = (more: Partial<MatchAnalysis>): MatchAnalysis => ({ source: 'Commentary', actions: [], seen: [], lastUpdatedUtc: '', ...more })

afterEach(() => vi.unstubAllGlobals())

describe('the charts of a match', () => {
  const full = analysis({
    actions: [
      action('Goal', 'Home', "21'", { player: 'Icardi', playerId: '7', x: 88.5, y: 50, isPenalty: true, expectedGoals: 0.76 }),
      action('ShotBlocked', 'Away', "30'", { player: 'Dzeko', x: 80, y: 40, expectedGoals: 0.04 }),
      action('Corner', 'Away', "31'"),
      action('ShotOffTarget', 'Away', "44'", { player: 'Tadic', x: 75, y: 60 }),
    ],
  })

  it('are all there when the source tells everything', () => {
    const markup = show(<Charts match={match('1', 'Finished')} analysis={full} events={[goal]} shots={3} />)
    const text = spoken(markup)
    expect(text).toContain('Baskı')
    expect(text).toContain('Gol beklentisi (xG) Galatasaray 0,76 Fenerbahçe 0,04')
    expect(text).toContain('1 şutun değeri yok')
    expect(text).toContain('Galatasaray 1 şut, 1 isabetli')
    expect(text).toContain('Fenerbahçe 2 şut, 0 isabetli')
    expect(text).toContain("21' Galatasaray Gol (penaltı) Icardi 0,76")
    expect(markup.match(/class="shot shot--(goal|on|off)" cx/g)).toHaveLength(3)
    expect(text).not.toContain('Dakikası bilinen şut')
  })

  it('say what they do not know when only counts were watched', () => {
    const watched = analysis({ source: 'Observed', actions: [action('ShotOnTarget', 'Home', "21'"), action('Corner', 'Away', "30'")], seen: [{ from: "20'", to: "60'" }] })
    const markup = show(<Charts match={match('1', 'Live', { clock: "60'" })} analysis={watched} events={[goal]} shots={4} />)
    const text = spoken(markup)
    expect(text).toContain('Dakikası bilinen şut: 1 / 4.')
    expect(text).toContain('Dakikalar, sunucumuzun sayının arttığını gördüğü andır')
    expect(text).toContain('şutların yerini ve gol beklentisini bildirmiyor')
    expect(markup.match(/chart__unseen/g)).toHaveLength(19)
    expect(text).not.toContain('Şut haritası')
    expect(text).not.toContain('Gol beklentisi (xG)')
  })

  it('show from when on a match is watched, before anything has happened', () => {
    const watched = analysis({ source: 'Observed', seen: [{ from: "20'", to: "25'" }] })
    const markup = show(<Charts match={match('1', 'Live', { clock: "25'" })} analysis={watched} events={[]} shots={4} />)
    expect(markup.match(/chart__unseen/g)).toHaveLength(19)
    expect(spoken(markup)).toContain('Dakikası bilinen şut: 0 / 4.')
    expect(markup).not.toContain('<table')
    expect(spoken(show(<Charts match={match('1', 'Finished')} analysis={watched} events={[]} shots={4} />))).toMatch(/^Veri kaynağı bu maçta/)
  })

  it('give way to a word about it if nobody knows when anything happened', () => {
    expect(spoken(show(<Charts match={match('1', 'Finished')} analysis={analysis({ source: null })} events={[goal]} shots={20} />, 'en'))).toMatch(/^The data source doesn’t say when/)
    expect(show(<Charts match={match('1', 'Live')} analysis={analysis({ source: null })} events={[]} shots={0} />)).toBe('')
    expect(show(<Charts match={match('1', 'Postponed')} analysis={analysis({ source: null })} events={[]} shots={null} />)).toBe('')
  })
})

describe('the summary', () => {
  const detail = (score: { home: number; away: number }): MatchDetail => ({
    match: match('1', 'Live', { score, clock: "21'" }), events: [goal], stats: [], lineups: null, info: null, previousMeetings: [], lastUpdatedUtc: '',
  })

  it('keeps to the score its events belong to', () => {
    // The score comes faster than the scorer: until the detail has caught up, it is told as it was.
    const text = spoken(show(<MatchSummary match={match('1', 'Live', { score: { home: 2, away: 0 }, clock: "24'" })} detail={detail({ home: 1, away: 0 })} />))
    expect(text).toContain('Maç sürüyor (21. dakika): Galatasaray 1-0 Fenerbahçe. Galatasaray 21. dakikada Icardi ile öne geçti.')
  })

  it('is not there before kickoff', () => {
    expect(show(<MatchSummary match={match('1')} detail={{ ...detail({ home: 0, away: 0 }), match: match('1'), events: [] }} />)).toBe('')
  })
})

describe('a live table', () => {
  const row = (rank: number, id: string, points: number): StandingsRow => ({
    rank, team: team(id, `Takım ${id}`), played: 1, wins: 0, draws: 0, losses: 0, goalsFor: 0, goalsAgainst: 0, goalDifference: 0, points, note: null, noteColor: null,
  })
  const official: Standings = { leagueCode: 'x', leagueName: 'X', lastUpdatedUtc: '', groups: [{ name: 'A', rows: [row(1, '1', 3), row(2, '2', 1)] }, { name: 'B', rows: [row(1, '3', 3)] }] }
  const { standings, moves } = withLive(official, {
    groups: [{ name: 'A', rows: [{ row: row(1, '2', 4), change: 1, isLive: true }, { row: row(2, '1', 3), change: -1, isLive: false }] }], counted: [], notCounted: [], lastUpdatedUtc: '',
  })

  it('takes the place of the official one, group by group', () => {
    expect(standings.groups.map(group => group.rows.map(({ team: { id }, points }) => [id, points]))).toEqual([[['2', 4], ['1', 3]], [['3', 3]]])
    expect(moves.get('2')).toEqual({ change: 1, isLive: true })
    expect(moves.has('3')).toBe(false)
  })

  it('tells who has moved and who is playing, not by colour alone', () => {
    const text = spoken(show(<FavoritesProvider><StandingsTable standings={standings} moves={moves} onNavigate={() => {}} /></FavoritesProvider>))
    expect(text).toMatch(/1 1 sıra yukarı Takım 2 .* 4 \(şu an oynuyor\)/)
    expect(text).toMatch(/2 1 sıra aşağı Takım 1/)
    expect(show(<FavoritesProvider><StandingsTable standings={official} onNavigate={() => {}} /></FavoritesProvider>)).not.toMatch(/table__move|points--live/)
  })
})
