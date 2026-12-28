import { describe, expect, it } from 'vitest'
import type { Match, MatchFeed } from '../api/types'
import type { Favorites } from './favorites'
import { buildFeed, feedRequest, filterFeed, missingFavorites, partitionFeed } from './feed'

const match = (
  id: string,
  kickoff: string,
  leagueCode: string,
  homeId: string,
  awayId: string,
  status: Match['status'] = 'Scheduled',
) => ({ id, kickoff, leagueCode, status, homeTeam: { id: homeId }, awayTeam: { id: awayId } }) as Match

const answer = (matches: Match[], competitions: { code: string; name: string }[] = []): MatchFeed =>
  ({ matches, competitions, missingTeams: [], missingLeagues: [] })

const derby = match('1', '2026-10-26T21:30:00+03:00', 'tur.1', 'gs', 'fb')
const europe = match('2', '2026-10-13T22:00:00+03:00', 'uefa.champions', 'gs', 'barca')
const other = match('3', '2026-10-17T19:00:00+03:00', 'tur.1', 'bjk', 'ts')

describe('buildFeed', () => {
  it('lists the matches soonest first', () => {
    expect(buildFeed(answer([other, derby, europe])).map(f => f.match.id)).toEqual(['2', '3', '1'])
  })

  it('names the competition of each match, by its code if nobody named it', () => {
    const feed = buildFeed(answer([europe, derby], [{ code: 'tur.1', name: 'Turkish Super Lig' }]))

    expect(feed.map(f => f.leagueName)).toEqual(['uefa.champions', 'Turkish Super Lig'])
  })

  it('is empty without favourites', () => {
    expect(buildFeed(answer([]))).toEqual([])
  })
})

describe('feedRequest and missingFavorites', () => {
  const starred = (teamId: string, name: string, leagueCode = 'tur.1') => ({ teamId, name, leagueCode, logoUrl: null })
  const favorites: Favorites = {
    teams: [starred('432', 'Galatasaray'), starred('x7', 'Damaged'), starred('436', 'Fenerbahçe')],
    leagues: [{ code: 'eng.1', name: 'Premier League' }, { code: '', name: 'Nameless' }],
    players: [],
  }

  it('asks for everything at once, but not for what no server could know', () => {
    expect(feedRequest(favorites)).toEqual({
      teams: [{ teamId: '432', leagueCode: 'tur.1' }, { teamId: '436', leagueCode: 'tur.1' }],
      leagues: ['eng.1'],
    })
  })

  it('asks for no more than the server answers at once', () => {
    const many = feedRequest({
      teams: Array.from({ length: 300 }, (_, i) => starred(`${i}`, `T${i}`)),
      leagues: Array.from({ length: 80 }, (_, i) => ({ code: `l.${i}`, name: `L${i}` })),
      players: [],
    })

    expect([many.teams.length, many.leagues.length]).toEqual([200, 50])
  })

  it('names whatever is not in the answer', () => {
    const asked = feedRequest(favorites)

    expect(missingFavorites(favorites, asked, { missingTeams: ['436'], missingLeagues: ['eng.1'] }))
      .toEqual(['Damaged', 'Fenerbahçe', 'Premier League', 'Nameless'])
    expect(missingFavorites(favorites, asked, { missingTeams: [], missingLeagues: [] })).toEqual(['Damaged', 'Nameless'])
  })
})

describe('partitionFeed', () => {
  it('separates finished and cancelled matches from live, scheduled and postponed ones', () => {
    const finished = match('1', '2026-10-01T19:00:00+03:00', 'tur.1', 'gs', 'bjk', 'Finished')
    const cancelled = match('2', '2026-10-05T19:00:00+03:00', 'tur.1', 'fb', 'ts', 'Cancelled')
    const live = match('3', '2026-10-10T19:00:00+03:00', 'tur.1', 'gs', 'fb', 'Live')
    const halfTime = match('4', '2026-10-10T19:00:00+03:00', 'eng.1', 'ars', 'che', 'HalfTime')
    const postponed = match('5', '2026-10-11T19:00:00+03:00', 'tur.1', 'bjk', 'ts', 'Postponed')
    const scheduled = match('6', '2026-10-12T19:00:00+03:00', 'tur.1', 'gs', 'ts', 'Scheduled')

    const feed = buildFeed(answer([live, halfTime, postponed, scheduled, finished, cancelled]))
    const { previous, upcoming } = partitionFeed(feed)

    expect(previous.map(f => f.match.id)).toEqual(['1', '2'])
    expect(upcoming.map(f => f.match.id)).toEqual(['3', '4', '5', '6'])
  })
})

describe('filterFeed', () => {
  const feed = buildFeed(answer([europe, derby, other]))

  it('keeps everything without a filter', () => {
    expect(filterFeed(feed, null)).toBe(feed)
  })

  it('narrows to one team, home or away', () => {
    expect(filterFeed(feed, { kind: 'team', teamId: 'fb' }).map(f => f.match.id)).toEqual(['1'])
    expect(filterFeed(feed, { kind: 'team', teamId: 'gs' }).map(f => f.match.id)).toEqual(['2', '1'])
  })

  it('narrows to one league', () => {
    expect(filterFeed(feed, { kind: 'league', code: 'tur.1' }).map(f => f.match.id)).toEqual(['3', '1'])
  })
})
