import type { LeagueMatches, Match } from '../api/types'
import type { Favorites } from './favorites'

/**
 * A day's matches arranged around the favourites: the matches of favourite teams collected on top, and the
 * favourite leagues ahead of the others. Nothing is removed: a favourite team's match is also still listed in
 * its league.
 */
export function pinFavorites(leagues: LeagueMatches[], favorites: Favorites): { teamMatches: Match[]; leagues: LeagueMatches[] } {
  const teamIds = new Set(favorites.teams.map(t => t.teamId))
  const leagueCodes = new Set(favorites.leagues.map(l => l.code))

  const teamMatches = leagues
    .flatMap(l => l.matches)
    .filter(m => teamIds.has(m.homeTeam.id) || teamIds.has(m.awayTeam.id))
    .sort((a, b) => Date.parse(a.kickoff) - Date.parse(b.kickoff))

  // Array.prototype.sort is stable: within each half the leagues keep their order.
  const ordered = [...leagues].sort((a, b) => Number(leagueCodes.has(b.code)) - Number(leagueCodes.has(a.code)))

  return { teamMatches, leagues: ordered }
}

export interface PersonalMatches {
  /** Those the visitor pinned. */
  pinned: Match[]
  /** Those of favourite teams. */
  teams: Match[]
  /** Those of the clubs of players the visitor follows. */
  players: Match[]
  /** By a match's id, the followed players of the two clubs: "Arda Güler, Kenan Yıldız". */
  names: ReadonlyMap<string, string>
}

/**
 * What stands above the leagues of a day. A match that belongs there for more than one reason is there once, in the
 * first of the three; the names of the players go with it wherever it is.
 * @param clubs For each player who is followed, their name and the id of their club, if it is known.
 */
export function personalMatches(
  leagues: LeagueMatches[], teamMatches: Match[], pinnedIds: ReadonlySet<string>, clubs: readonly { name: string; teamId: string | undefined }[],
): PersonalMatches {
  const all = leagues.flatMap(league => league.matches).sort((a, b) => Date.parse(a.kickoff) - Date.parse(b.kickoff))
  const names = new Map<string, string>()
  for (const { id, homeTeam, awayTeam } of clubs.length > 0 ? all : []) {
    const inIt = clubs.filter(({ teamId }) => teamId === homeTeam.id || teamId === awayTeam.id)
    if (inIt.length > 0) names.set(id, inIt.map(({ name }) => name).join(', '))
  }

  const pinned = all.filter(({ id }) => pinnedIds.has(id))
  const teams = teamMatches.filter(({ id }) => !pinnedIds.has(id))
  const teamIds = new Set(teams.map(({ id }) => id))
  return { pinned, teams, players: all.filter(({ id }) => names.has(id) && !pinnedIds.has(id) && !teamIds.has(id)), names }
}
