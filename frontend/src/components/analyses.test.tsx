import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { LeaderBoard, PlayerForm, PlayerNumbers, TeamForm } from '../api/types'
import type { Language } from '../i18n/language'
import { dictionaries } from '../i18n/language'
import { I18nContext } from '../i18n/useI18n'
import { ComparisonView, PlayerNumbersView } from '../players/PlayerFormSection'
import { PlayerProfileContext } from '../players/usePlayerProfile'
import { stubDevice } from '../testDevice'
import { match, team } from '../testMatch'
import { BoardsView } from './LeadersPanel'
import { TeamFormView } from './LeagueTables'

const show = (content: React.ReactNode, language: Language = 'tr') => {
  stubDevice()
  return renderToStaticMarkup(
    <I18nContext.Provider value={{ language, t: dictionaries[language], setLanguage: () => {} }}>
      <PlayerProfileContext.Provider value={() => {}}>{content}</PlayerProfileContext.Provider>
    </I18nContext.Provider>,
  )
}
const spoken = (markup: string) => markup.replace(/<[^>]+>/g, ' ').replace(/&#x27;/g, "'").replace(/\s+/g, ' ').trim()

const numbers = (some: Partial<PlayerNumbers> = {}): PlayerNumbers => ({
  matches: 0, starts: 0, minutes: 0, goals: 0, assists: 0, shots: 0, shotsOnTarget: 0, tackles: 0, foulsCommitted: 0, foulsSuffered: 0,
  yellowCards: 0, redCards: 0, saves: 0, goalsConceded: 0, cleanSheets: 0,
  passes: null, accuratePasses: null, keyPasses: null, interceptions: null, recoveries: null, duels: null, duelsWon: null, ...some,
})

afterEach(() => vi.unstubAllGlobals())

describe('a player’s form', () => {
  const form: PlayerForm = {
    leagueCode: 'tur.1', playerId: '9', lastUpdatedUtc: '',
    season: numbers({ matches: 12, minutes: 900, goals: 8 }),
    lastTen: numbers({ matches: 10, minutes: 720, goals: 8 }),
    lastFive: numbers({ matches: 5, minutes: 170, goals: 1 }),
    matches: Array.from({ length: 10 }, (_, i) => ({ match: match(`${i}`, 'Finished'), teamId: `${i}a`, numbers: numbers({ matches: 1, minutes: 80, goals: i === 0 ? 2 : 0 }) })),
  }

  it('is shown per 90 minutes, without a number where there is too little to go by', () => {
    const text = spoken(show(<PlayerNumbersView form={form} isGoalkeeper={false} />))
    expect(text).toContain('Sezon Son 10 Son 5')
    expect(text).toContain('Dakika 900 720 170')
    expect(text).toContain('Gol 0,80 1,00 –')
    expect(text).toContain('Sezonda 450, son 10 maçta 300, son 5 maçta 180 dakika gerekir')
    // Not counted here, and so not mentioned.
    expect(text).not.toContain('Pas isabeti')
  })

  it('lists the latest matches from the player’s side', () => {
    const text = spoken(show(<PlayerNumbersView form={form} isGoalkeeper={false} />))
    expect(text).toContain('Galatasaray D · 26.12.26 1-2 80 2 0')
    expect(spoken(show(<PlayerNumbersView form={form} isGoalkeeper />, 'en'))).toContain('Match Result Min Sv GC')
  })
})

describe('two players side by side', () => {
  const first = { name: 'Icardi', numbers: numbers({ matches: 10, minutes: 900, goals: 8, foulsCommitted: 10 }) }
  const second = { name: 'Dzeko', numbers: numbers({ matches: 10, minutes: 450, goals: 3, foulsCommitted: 10 }) }

  it('are compared per 90 minutes, and the better one isn’t told by looks alone', () => {
    const text = spoken(show(<ComparisonView first={first} second={second} isGoalkeeper={false} />))
    expect(text).toContain('Icardi Dzeko')
    expect(text).toContain('0,80 (daha iyi) Gol 0,60')
    expect(text).toContain('1,00 (daha iyi) Yaptığı faul 2,00')
  })

  it('are not where one of them has played too little', () => {
    const text = spoken(show(<ComparisonView first={first} second={{ name: 'Dzeko', numbers: numbers({ matches: 5, minutes: 449, goals: 3 }) }} isGoalkeeper={false} />))
    expect(text).toContain('90 dakika başına karşılaştırılmadı: Dzeko 450 dakikadan az oynadı')
    expect(text).not.toContain('Yaptığı faul')
  })
})

describe('further leaderboards', () => {
  const entry = { playerId: '1', playerName: 'Icardi', team: team('432', 'Galatasaray'), position: null, value: 1.05, total: 7, minutes: 1600, photoUrl: null }
  const board = (more: Partial<LeaderBoard>): LeaderBoard => ({ kind: 'GoalsPer90', entries: [entry], minMinutes: 510, ...more })

  it('say how much a number per 90 minutes is made of, and who isn’t on them', () => {
    const text = spoken(show(<BoardsView leagueCode="tur.1" boards={[board({}), board({ kind: 'AssistsPer90', entries: [] })]} onNavigate={() => {}} />))
    expect(text).toContain('90 dk başına gol 1')
    expect(text).toContain('7 gol 1.600 dk 1,05')
    expect(text).toContain('Henüz kayıtlı istatistik yok.')
    expect(text).toContain('Yalnızca en az 510 dakika oynayanlar')
  })

  it('give plain counts otherwise, the same rank for the same count', () => {
    const plain = { ...entry, value: 40, total: null, minutes: null }
    const text = spoken(show(<BoardsView leagueCode="tur.1" boards={[board({ kind: 'Shots', minMinutes: null, entries: [plain, { ...plain, playerId: '2', playerName: 'Dzeko' }] })]} onNavigate={() => {}} />, 'en'))
    expect(text).toMatch(/1 \S* ?Icardi Galatasaray 40 1 \S* ?Dzeko Galatasaray 40/)
    expect(text).not.toContain('Only players with')
  })
})

describe('a team’s form', () => {
  const record = (wins: number, draws: number, losses: number) => ({ played: wins + draws + losses, wins, draws, losses, goalsFor: 9, goalsAgainst: 4 })

  it('leaves out stretches that would say the same as the season', () => {
    const form: TeamForm = { team: team('1', 'A'), all: record(4, 1, 1), home: record(3, 0, 0), away: record(1, 1, 1), lastTen: record(4, 1, 1), lastFive: record(3, 1, 1), cleanSheets: 2, scoreless: 1, last: [] }
    const text = spoken(show(<TeamFormView form={form} />))
    expect(text).toContain('Sezon 6 4 1 1 9:4 2,17')
    expect(text).toContain('Son 5 5 3 1 1 9:4 2,00')
    expect(text).not.toContain('Son 10')
    expect(text).toContain('Gol yemediği maç: 2/6 · Gol atamadığı maç: 1/6')
  })
})
