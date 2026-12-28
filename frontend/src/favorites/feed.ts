import type { Match, MatchFeed, MatchFeedRequest } from '../api/types'
import type { Favorites } from './favorites'

/** One match in the favourites feed (previous, live, or upcoming), with its competition's name. */
export interface FeedItem {
  match: Match
  /** Beside the name it is what the name is translated by. */
  leagueCode: string
  leagueName: string
}

/** Narrows the feed to one favourite: a team (by id) or a league (by code). */
export type FeedFilter = { kind: 'team'; teamId: string } | { kind: 'league'; code: string } | null

export interface FeedPartitions {
  /** Finished and cancelled matches, oldest first (most recent sits at the bottom, right above upcoming). */
  previous: FeedItem[]
  /** Live, half-time, scheduled, and postponed matches, soonest first. */
  upcoming: FeedItem[]
}

/** As many as an account can have, and as the server answers for at once. */
const MaxTeams = 200
const MaxLeagues = 50

/** What the server is asked for: only what it could know, as it turns a question with nonsense in it away as a whole. */
export function feedRequest({ teams, leagues }: Favorites): MatchFeedRequest {
  return {
    teams: teams
      .filter(({ teamId, leagueCode }) => /^[0-9]{1,15}$/.test(teamId) && isCode(leagueCode))
      .slice(0, MaxTeams)
      .map(({ teamId, leagueCode }) => ({ teamId, leagueCode })),
    leagues: leagues.map(({ code }) => code).filter(isCode).slice(0, MaxLeagues),
  }
}

const isCode = (code: string) => code.length > 0 && code.length <= 50

/** The names of the favourites whose matches aren't in the answer, though there may be some. */
export function missingFavorites({ teams, leagues }: Favorites, asked: MatchFeedRequest, feed: Pick<MatchFeed, 'missingTeams' | 'missingLeagues'>): string[] {
  const answeredTeams = new Set(asked.teams.map(({ teamId }) => teamId).filter(id => !feed.missingTeams.includes(id)))
  const answeredLeagues = new Set(asked.leagues.filter(code => !feed.missingLeagues.includes(code)))
  return [
    ...teams.filter(({ teamId }) => !answeredTeams.has(teamId)).map(({ name }) => name),
    ...leagues.filter(({ code }) => !answeredLeagues.has(code)).map(({ name }) => name),
  ]
}

/** The previous, live and upcoming matches of the favourite teams and leagues as one list, oldest first. */
export function buildFeed({ matches, competitions }: Pick<MatchFeed, 'matches' | 'competitions'>): FeedItem[] {
  const names = new Map(competitions.map(({ code, name }) => [code, name]))
  return [...matches]
    .sort((a, b) => Date.parse(a.kickoff) - Date.parse(b.kickoff) || a.id.localeCompare(b.id))
    .map(match => ({ match, leagueCode: match.leagueCode, leagueName: names.get(match.leagueCode) ?? match.leagueCode }))
}

export function partitionFeed(feed: FeedItem[]): FeedPartitions {
  const previous: FeedItem[] = []
  const upcoming: FeedItem[] = []
  for (const item of feed) {
    if (item.match.status === 'Finished' || item.match.status === 'Cancelled') previous.push(item)
    else upcoming.push(item)
  }
  return { previous, upcoming }
}

export function filterFeed(feed: FeedItem[], filter: FeedFilter): FeedItem[] {
  if (!filter) return feed
  return filter.kind === 'team'
    ? feed.filter(({ match }) => match.homeTeam.id === filter.teamId || match.awayTeam.id === filter.teamId)
    : feed.filter(({ match }) => match.leagueCode === filter.code)
}
