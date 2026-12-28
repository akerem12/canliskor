import { describe, expect, it } from 'vitest'
import type { LeagueMatches, Match } from '../api/types'
import type { Favorites } from './favorites'
import { noFavorites } from './favorites'
import { personalMatches, pinFavorites } from './pinned'

const match = (id: string, kickoff: string, homeId: string, awayId: string) =>
  ({ id, kickoff, homeTeam: { id: homeId }, awayTeam: { id: awayId } }) as Match

const league = (code: string, ...matches: Match[]): LeagueMatches => ({ code, name: code, lastUpdatedUtc: '', matches })

const day = [
  league('uefa.nations', match('1', '2026-10-05T21:45:00+03:00', 'ita', 'tur')),
  league('arg.1', match('2', '2026-10-05T23:00:00+03:00', 'boca', 'river')),
  league('tur.1', match('3', '2026-10-05T19:00:00+03:00', 'gs', 'kas'), match('4', '2026-10-05T16:00:00+03:00', 'bjk', 'ts')),
]

const favorites = (teamIds: string[], leagueCodes: string[]): Favorites => ({
  teams: teamIds.map(teamId => ({ leagueCode: 'x', teamId, name: teamId, logoUrl: null })),
  leagues: leagueCodes.map(code => ({ code, name: code })),
  players: [],
})

describe('pinFavorites', () => {
  it('changes nothing without favourites', () => {
    const pinned = pinFavorites(day, noFavorites)

    expect(pinned.teamMatches).toEqual([])
    expect(pinned.leagues.map(l => l.code)).toEqual(['uefa.nations', 'arg.1', 'tur.1'])
  })

  it('collects the matches of favourite teams, home or away, in kickoff order', () => {
    const pinned = pinFavorites(day, favorites(['tur', 'gs'], []))

    expect(pinned.teamMatches.map(m => m.id)).toEqual(['3', '1'])
  })

  it('moves favourite leagues to the front and keeps the rest in order', () => {
    const pinned = pinFavorites(day, favorites([], ['tur.1']))

    expect(pinned.leagues.map(l => l.code)).toEqual(['tur.1', 'uefa.nations', 'arg.1'])
  })

  it('keeps a favourite team\'s match in its league too', () => {
    const pinned = pinFavorites(day, favorites(['gs'], []))

    expect(pinned.leagues.find(l => l.code === 'tur.1')?.matches.map(m => m.id)).toEqual(['3', '4'])
    expect(day.map(l => l.code)).toEqual(['uefa.nations', 'arg.1', 'tur.1'])
  })
})

describe('personalMatches', () => {
  const none = new Set<string>()
  const clubs = [{ name: 'Icardi', teamId: 'gs' }, { name: 'Çalhanoğlu', teamId: 'tur' }, { name: 'Yıldız', teamId: 'tur' }, { name: 'Unknown', teamId: undefined }]
  const ids = (matches: Match[]) => matches.map(({ id }) => id)

  it('lists the matches of the players’ clubs in the order they start, with the names', () => {
    const { pinned, teams, players, names } = personalMatches(day, [], none, clubs)
    expect([pinned, teams]).toEqual([[], []])
    expect(ids(players)).toEqual(['3', '1'])
    expect([...names]).toEqual([['3', 'Icardi'], ['1', 'Çalhanoğlu, Yıldız']])
  })

  it('has a match only once: pinned before favourite team before player, the names always with it', () => {
    const { teamMatches } = pinFavorites(day, favorites(['tur', 'gs'], []))
    const { pinned, teams, players, names } = personalMatches(day, teamMatches, new Set(['3', '2']), clubs)
    expect([ids(pinned), ids(teams), ids(players)]).toEqual([['3', '2'], ['1'], []])
    expect(names.get('3')).toBe('Icardi')
  })

  it('is empty for whoever pinned nothing and follows nobody', () => {
    const { pinned, teams, players, names } = personalMatches(day, [], none, [])
    expect([pinned, teams, players, names.size]).toEqual([[], [], [], 0])
  })
})
