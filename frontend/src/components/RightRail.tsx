import { getStandings } from '../api/http'
import type { LeagueMatches, Match } from '../api/types'
import { isInPlay } from '../api/types'
import { useFetch } from '../api/useFetch'
import { useFavorites } from '../favorites/useFavorites'
import { useI18n } from '../i18n/useI18n'
import { domesticLeague } from '../leagueCountry'
import type { Route } from '../route'
import { standingsZoneColor } from '../standingsZones'
import { formatTime } from '../time'
import { LeagueLogo, Skeleton, TeamLogo } from './common'
import { ChevronRightIcon, StarIcon } from './Icons'

interface Props {
  leagues: LeagueMatches[]
  /** False until the day's matches are there: before that "no matches" would be wrong. */
  isReady: boolean
  route: Route
  onNavigate: (route: Route) => void
}

/** Contextual right companion column: live/upcoming quick tracker, mini standings, and favourites snapshot. */
export function RightRail({ leagues, isReady, route, onNavigate }: Props) {
  const { t } = useI18n()
  const { favorites } = useFavorites()

  const allMatches = leagues.flatMap(league => league.matches)
  const liveMatches = allMatches.filter(match => isInPlay(match.status))
  const upcomingMatches = allMatches
    .filter(match => match.status === 'Scheduled')
    .sort((a, b) => Date.parse(a.kickoff) - Date.parse(b.kickoff))

  const featuredMatches = (liveMatches.length > 0 ? liveMatches : upcomingMatches).slice(0, 4)
  const featuredTitle = liveMatches.length > 0 ? t.rightRail.liveAndNext : t.rightRail.upcomingToday

  const standingsLeagueCode =
    route.view === 'league' || route.view === 'match' || route.view === 'team'
      ? route.leagueCode
      : domesticLeague(leagues.map(l => l.code)) ?? (isReady ? 'tur.1' : null)

  return (
    <div className="rail">
      {/* Live / Next Up widget */}
      <section className="rail-card" aria-label={featuredTitle}>
        <header className="rail-card__head">
          <h3>
            {liveMatches.length > 0 && <span className="pulse" aria-hidden />}
            {featuredTitle}
          </h3>
        </header>
        {featuredMatches.length === 0 && !isReady ? (
          <Skeleton rows={3} height={34} />
        ) : featuredMatches.length === 0 ? (
          <p className="rail-card__empty">{t.rightRail.noMatchesToday}</p>
        ) : (
          <ul className="mini-matches">
            {featuredMatches.map(match => (
              <MiniMatchRow key={match.id} match={match} onNavigate={onNavigate} />
            ))}
          </ul>
        )}
      </section>

      {/* Contextual mini standings */}
      {/* Which league it is depends on who plays today; asked for before that is known, it would be asked for twice. */}
      {standingsLeagueCode && <MiniStandingsCard leagueCode={standingsLeagueCode} onNavigate={onNavigate} />}

      {/* Compact favourites snapshot */}
      {(favorites.teams.length > 0 || favorites.leagues.length > 0) && (
        <section className="rail-card" aria-label={t.rightRail.quickFavourites}>
          <header className="rail-card__head">
            <h3>
              <StarIcon filled size={13} className="rail-card__star" />
              {t.rightRail.quickFavourites}
            </h3>
            <button className="rail-card__link" onClick={() => onNavigate({ view: 'favorites' })}>
              {t.favourites.all}
              <ChevronRightIcon size={13} />
            </button>
          </header>
          <div className="rail-chips">
            {favorites.teams.slice(0, 4).map(team => (
              <button
                key={team.teamId}
                className="rail-chip"
                onClick={() => onNavigate({ view: 'team', leagueCode: team.leagueCode, teamId: team.teamId })}
              >
                <TeamLogo team={{ id: team.teamId, name: team.name, shortName: team.name, logoUrl: team.logoUrl }} size={16} />
                <span>{team.name}</span>
              </button>
            ))}
            {favorites.leagues.slice(0, Math.max(0, 4 - favorites.teams.length)).map(league => (
              <button
                key={league.code}
                className="rail-chip"
                onClick={() => onNavigate({ view: 'league', leagueCode: league.code })}
              >
                <LeagueLogo code={league.code} size={16} />
                <span>{league.name}</span>
              </button>
            ))}
          </div>
        </section>
      )}
    </div>
  )
}

function MiniMatchRow({ match, onNavigate }: { match: Match; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const live = isInPlay(match.status)
  const label = match.status === 'Live'
    ? (match.clock ?? t.status.liveShort)
    : match.status === 'HalfTime'
      ? t.status.halfTimeShort
      : formatTime(match.kickoff)

  return (
    <li>
      <button
        className={live ? 'mini-match mini-match--live' : 'mini-match'}
        onClick={() => onNavigate({ view: 'match', leagueCode: match.leagueCode, matchId: match.id })}
      >
        <div className="mini-match__teams">
          <div className="mini-match__side">
            <TeamLogo team={match.homeTeam} size={16} />
            <span className="mini-match__name">{match.homeTeam.shortName}</span>
            {match.score && <strong className="mini-match__score">{match.score.home}</strong>}
          </div>
          <div className="mini-match__side">
            <TeamLogo team={match.awayTeam} size={16} />
            <span className="mini-match__name">{match.awayTeam.shortName}</span>
            {match.score && <strong className="mini-match__score">{match.score.away}</strong>}
          </div>
        </div>
        <span className={live ? 'mini-match__time mini-match__time--live' : 'mini-match__time'}>{label}</span>
      </button>
    </li>
  )
}

function MiniStandingsCard({ leagueCode, onNavigate }: { leagueCode: string; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const standings = useFetch(`standings/${leagueCode}`, signal => getStandings(leagueCode, signal))
  const firstGroup = standings.data?.groups[0]
  if (standings.data && (!firstGroup || firstGroup.rows.length === 0)) return null

  return (
    <section className="rail-card" aria-label={t.rightRail.standingsTitle}>
      <header className="rail-card__head">
        <h3 className="rail-card__title-truncate">
          <LeagueLogo code={leagueCode} size={16} />
          <span>{standings.data?.leagueName ?? t.rightRail.standingsTitle}</span>
        </h3>
        <button className="rail-card__link" onClick={() => onNavigate({ view: 'league', leagueCode })}>
          {t.rightRail.fullTable}
          <ChevronRightIcon size={13} />
        </button>
      </header>
      {standings.loading && <Skeleton rows={5} height={22} />}
      {firstGroup && (
        <table className="mini-table">
          <thead>
            <tr>
              <th>#</th>
              <th className="mini-table__team">{t.table.team}</th>
              <th>{t.table.played}</th>
              <th>{t.table.difference}</th>
              <th>{t.table.points}</th>
            </tr>
          </thead>
          <tbody>
            {firstGroup.rows.slice(0, 6).map(row => {
              const color = standingsZoneColor(row.note, row.noteColor)
              return (
                <tr key={row.team.id}>
                  <td className="mini-table__rank" style={color ? { boxShadow: `inset 2px 0 0 ${color}` } : undefined}>
                    {row.rank}
                  </td>
                <td className="mini-table__team">
                  <button
                    className="mini-table__link"
                    onClick={() => onNavigate({ view: 'team', leagueCode, teamId: row.team.id })}
                  >
                    <TeamLogo team={row.team} size={16} />
                    <span>{row.team.shortName}</span>
                  </button>
                </td>
                <td>{row.played}</td>
                <td>{row.goalDifference > 0 ? `+${row.goalDifference}` : row.goalDifference}</td>
                  <td className="mini-table__pts">{row.points}</td>
                </tr>
              )
            })}
          </tbody>
        </table>
      )}
    </section>
  )
}
