import { describe, expect, it } from 'vitest'
import type { Match, MatchStatus, MatchUpdatedMessage } from '../api/types'
import { tr } from '../i18n/tr'
import { accountWishes, describeUpdate, isMatchMuted, isMatchWatched, noAlerts, parseAlertSettings, pushWishes, toggleMatch, wantsAlert, withoutScore } from './alerts'

const match = (status: MatchStatus, score: [number, number] | null, clock: string | null = null): Match => ({
  id: '77',
  leagueCode: 'tur.1',
  kickoff: '2026-10-09T20:00:00+03:00',
  status,
  clock,
  homeTeam: { id: 'gs', name: 'Galatasaray', shortName: 'Galatasaray', logoUrl: null },
  awayTeam: { id: 'fb', name: 'Fenerbahce', shortName: 'Fenerbahce', logoUrl: null },
  score: score && { home: score[0], away: score[1] },
  venue: null,
  odds: null,
})

const update = (m: Match, changed: 'score' | 'status' | 'clock'): MatchUpdatedMessage =>
  ({ match: m, scoreChanged: changed === 'score', statusChanged: changed === 'status' })

describe('describeUpdate', () => {
  it('announces a goal with the scorer\'s team, the minute and the score', () => {
    const alert = describeUpdate(match('Live', [0, 0], "66'"), update(match('Live', [1, 0], "67'"), 'score'))

    expect(alert).toEqual({ title: '⚽ Goal for Galatasaray!', body: "67' · Galatasaray 1 - 0 Fenerbahce", tag: '77:score:1' })
  })

  it('names the away team when it scores', () => {
    expect(describeUpdate(match('Live', [1, 0]), update(match('Live', [1, 1], "80'"), 'score'))?.title).toBe('⚽ Goal for Fenerbahce!')
  })

  it('announces a goal without naming a team when the earlier score is unknown', () => {
    expect(describeUpdate(undefined, update(match('Live', [2, 1], "80'"), 'score'))?.title).toBe('⚽ Goal!')
  })

  it('says so when a goal is taken back', () => {
    const alert = describeUpdate(match('Live', [1, 0]), update(match('Live', [0, 0], "70'"), 'score'))

    expect(alert?.title).toBe('Goal ruled out')
    expect(alert?.body).toBe('Galatasaray 0 - 0 Fenerbahce')
  })

  it('announces kick-off, half time, the second half and full time', () => {
    const titles = [
      describeUpdate(match('Scheduled', null), update(match('Live', [0, 0], "1'"), 'status')),
      describeUpdate(match('Live', [1, 0], "45'"), update(match('HalfTime', [1, 0]), 'status')),
      describeUpdate(match('HalfTime', [1, 0]), update(match('Live', [1, 0], "46'"), 'status')),
      describeUpdate(match('Live', [2, 1], "90'"), update(match('Finished', [2, 1]), 'status')),
    ].map(a => a?.title)

    expect(titles).toEqual(['Kick-off', 'Half time', 'Second half under way', 'Full time'])
  })

  it('puts the final score in the full-time alert', () => {
    expect(describeUpdate(undefined, update(match('Finished', [2, 1]), 'status'))?.body).toBe('Galatasaray 2 - 1 Fenerbahce')
  })

  it('guesses from the clock when the earlier state is unknown', () => {
    expect(describeUpdate(undefined, update(match('Live', [0, 0], "1'"), 'status'))?.title).toBe('Kick-off')
    expect(describeUpdate(undefined, update(match('Live', [0, 0], "46'"), 'status'))?.title).toBe('Second half under way')
    // Noticed late: no longer a kick-off.
    expect(describeUpdate(undefined, update(match('Live', [0, 0], "23'"), 'status'))).toBeNull()
  })

  it('announces a match called off', () => {
    expect(describeUpdate(match('Scheduled', null), update(match('Postponed', null), 'status'))?.title).toBe('Match postponed')
    expect(describeUpdate(match('Scheduled', null), update(match('Cancelled', null), 'status'))?.title).toBe('Match cancelled')
  })

  it('speaks the language it is given', () => {
    const goal = describeUpdate(match('Live', [0, 0], "66'"), update(match('Live', [1, 0], "67'"), 'score'), tr)
    const fullTime = describeUpdate(match('Live', [2, 1], "90'"), update(match('Finished', [2, 1]), 'status'), tr)

    expect(goal?.title).toBe('⚽ Galatasaray gol attı!')
    expect(fullTime?.title).toBe('Maç sonu')
  })

  it('stays quiet when only the clock moved', () => {
    expect(describeUpdate(match('Live', [1, 0], "66'"), update(match('Live', [1, 0], "67'"), 'clock'))).toBeNull()
  })

  it('gives each kind of event its own tag', () => {
    const tags = [
      describeUpdate(match('Live', [0, 0]), update(match('Live', [1, 0]), 'score')),
      describeUpdate(match('Live', [1, 0]), update(match('Live', [2, 0]), 'score')),
      describeUpdate(match('Live', [2, 0]), update(match('Finished', [2, 0]), 'status')),
    ].map(a => a?.tag)

    expect(new Set(tags).size).toBe(3)
  })
})

describe('wantsAlert', () => {
  const game = match('Live', [0, 0])

  it('alerts whenever a favourite team plays', () => {
    expect(wantsAlert(game, noAlerts, new Set(['fb']))).toBe(true)
    expect(wantsAlert(game, noAlerts, new Set(['bjk']))).toBe(false)
  })

  it('alerts for a watched match whoever plays', () => {
    expect(wantsAlert(game, toggleMatch(noAlerts, game), new Set())).toBe(true)
  })

  it('stays quiet for a muted match of a favourite team', () => {
    const favorites = new Set(['fb'])

    expect(wantsAlert(game, toggleMatch(noAlerts, game, favorites), favorites)).toBe(false)
  })
})

describe('toggleMatch', () => {
  it('starts and stops watching a match', () => {
    const game = match('Scheduled', null)
    const watching = toggleMatch(noAlerts, game)

    expect(watching.matches).toEqual([{ id: '77', leagueCode: 'tur.1', kickoff: '2026-10-09T20:00:00+03:00' }])
    expect(isMatchWatched(watching, '77')).toBe(true)
    expect(toggleMatch(watching, game).matches).toEqual([])
  })

  it('mutes a favourite team\'s match and turns it back on, the team staying a favourite', () => {
    const game = match('Scheduled', null)
    const favorites = new Set(['fb'])

    const muted = toggleMatch(noAlerts, game, favorites)
    expect(isMatchMuted(muted, '77')).toBe(true)
    expect(muted.matches).toEqual([])
    expect(favorites.has('fb')).toBe(true)

    expect(toggleMatch(muted, game, favorites)).toEqual(noAlerts)
  })

  it('drops a match picked with the bell when it is muted as a favourite\'s match', () => {
    const game = match('Scheduled', null)

    const muted = toggleMatch(toggleMatch(noAlerts, game), game, new Set(['gs']))

    expect(isMatchWatched(muted, '77')).toBe(false)
    expect(isMatchMuted(muted, '77')).toBe(true)
  })
})

describe('pushWishes', () => {
  const game = match('Scheduled', null)

  it('asks for everything about the favourite teams and the watched matches', () => {
    expect(pushWishes(toggleMatch(noAlerts, game), new Set(['gs', 'fb']), [], 'tr'))
      .toEqual({ language: 'tr', teamIds: ['fb', 'gs'], matchIds: ['77'], mutedMatchIds: [], players: [], kickoffReminder: true, lineupAlerts: true })
  })

  it('tells the server which of the favourites\' matches are muted', () => {
    const favorites = new Set(['fb'])

    expect(pushWishes(toggleMatch(noAlerts, game, favorites), favorites, [], 'en')?.mutedMatchIds).toEqual(['77'])
  })

  it('asks for nothing when there is nothing to follow', () => {
    expect(pushWishes(noAlerts, new Set(), [], 'en')).toBeNull()
  })

  it('asks for what was chosen of each player, also when nothing else is followed', () => {
    const player = { leagueCode: 'tur.1', name: 'X', team: null, muted: false }
    const silent = [{ ...player, playerId: '3', alerts: ['goal' as const], muted: true }, { ...player, playerId: '4', alerts: [] }]

    expect(pushWishes(noAlerts, new Set(), [...silent, { ...player, playerId: '9', alerts: ['goal', 'best'] }], 'tr'))
      .toMatchObject({ teamIds: [], players: [{ id: '9', alerts: ['goal', 'best'] }] })
    expect(pushWishes(noAlerts, new Set(), silent, 'tr')).toBeNull()
    // The account's are the server's to know.
    expect(accountWishes('tr').players).toEqual([])
  })

  it('tells the quiet hours and that scores are hidden, for a guest as for an account, and only if they are set', () => {
    const device = { quietHours: { from: 23, to: 8 }, hideScores: true }
    expect(pushWishes(noAlerts, new Set(['gs']), [], 'tr', device)).toMatchObject(device)
    expect(accountWishes('tr', device)).toMatchObject(device)
    for (const wishes of [pushWishes(noAlerts, new Set(['gs']), [], 'tr', { quietHours: null, hideScores: false }), accountWishes('tr')]) {
      expect(wishes).not.toHaveProperty('quietHours')
      expect(wishes).not.toHaveProperty('hideScores')
    }
  })
})

describe('withoutScore', () => {
  const told = (before: Match, now: Match, changed: 'score' | 'status') => withoutScore(describeUpdate(before, update(now, changed), tr)!, now, tr)

  it('says of a goal, given or taken back, only that there is news, always in the same words', () => {
    const first = told(match('Live', [0, 0]), match('Live', [1, 0], "67'"), 'score')
    expect(first).toEqual({ title: 'Galatasaray - Fenerbahce', body: 'Maçta yeni bir gelişme var.', tag: '77:news' })
    expect(told(match('Live', [1, 0]), match('Live', [1, 1], "80'"), 'score')).toEqual(first)
    expect(told(match('Live', [1, 1]), match('Live', [1, 0], "82'"), 'score')).toEqual(first)
  })

  it('still says when a match is over, without how it ended', () => {
    const over = told(match('Live', [2, 1]), match('Finished', [2, 1]), 'status')
    expect(over.body).toBe('Galatasaray - Fenerbahce')
    expect(`${over.title} ${over.body}`).not.toMatch(/\d/)
  })
})

describe('parseAlertSettings', () => {
  const kickoff = '2026-10-09T20:00:00+03:00'
  const at = (iso: string) => Date.parse(iso)

  it('reads back what was stored', () => {
    const settings = { matches: [{ id: '77', leagueCode: 'tur.1', kickoff }], muted: [{ id: '78', leagueCode: 'tur.1', kickoff }] }

    expect(parseAlertSettings(JSON.stringify(settings), at('2026-10-09T18:00:00Z'))).toEqual(settings)
  })

  it('keeps the watched matches of settings stored by earlier versions and drops their switches', () => {
    const stored = JSON.stringify({ teamAlerts: false, matches: [{ id: '77', leagueCode: 'tur.1', kickoff }], kickoffReminder: false, lineupAlerts: true })

    expect(parseAlertSettings(stored, at('2026-10-09T18:00:00Z'))).toEqual({ matches: [{ id: '77', leagueCode: 'tur.1', kickoff }], muted: [] })
  })

  it('forgets matches a day after kickoff', () => {
    const stored = JSON.stringify({ matches: [{ id: '77', leagueCode: 'tur.1', kickoff }], muted: [{ id: '78', leagueCode: 'tur.1', kickoff }] })

    expect(parseAlertSettings(stored, at('2026-10-10T16:59:00Z')).matches).toHaveLength(1)
    expect(parseAlertSettings(stored, at('2026-10-10T16:59:00Z')).muted).toHaveLength(1)
    expect(parseAlertSettings(stored, at('2026-10-10T17:00:00Z'))).toEqual(noAlerts)
  })

  it('starts with nothing watched when nothing usable is stored', () => {
    for (const stored of [null, '', '{broken', '"text"', 'null', '{"matches":[{"id":1}, null]}']) {
      expect(parseAlertSettings(stored, 0)).toEqual(noAlerts)
    }
  })
})
