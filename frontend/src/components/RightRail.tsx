import { getStandings } from '../api/http'
import type { LeagueMatches, Match } from '../api/types'
import { isInPlay } from '../api/types'
import { useFetch } from '../api/useFetch'
import { useI18n } from '../i18n/useI18n'
import { domesticLeague } from '../leagueCountry'
import type { Route } from '../route'
import { useSpoilers } from '../spoilers'
import { formatKickoff } from '../time'
import { HiddenScore, LeagueLogo, Skeleton, TeamLogo } from './common'
import { ChevronRightIcon } from './Icons'
import { MiniTable } from './MiniTable'

interface Props {
  leagues: LeagueMatches[]
  /** False until the day's matches are there: before that "no matches" would be wrong. */
  isReady: boolean
  route: Route
  onOpen: (match: Match) => void
  onNavigate: (route: Route) => void
}

/** Beside every page: what is on now or comes next, and a table that goes with the page. */
export function RightRail({ leagues, isReady, route, onOpen, onNavigate }: Props) {
  const { t } = useI18n()

  const matches = leagues.flatMap(league => league.matches)
  const live = matches.filter(match => isInPlay(match.status))
  const upcoming = matches
    .filter(match => match.status === 'Scheduled')
    .sort((a, b) => Date.parse(a.kickoff) - Date.parse(b.kickoff))
  const featured = live.length > 0 ? live.slice(0, 4) : upcoming.slice(0, 4)
  const title = live.length > 0 ? t.rightRail.liveNow : t.rightRail.upcoming

  const tableCode = 'leagueCode' in route ? route.leagueCode
    : domesticLeague(leagues.map(league => league.code)) ?? (isReady ? 'tur.1' : null)

  return (
    <div className="rail">
      <section className="rail-card" aria-label={title}>
        <header className="rail-card__head"><h2>{title}</h2></header>
        {featured.length > 0
          ? (
            <ul className="mini-matches">
              {featured.map(match => <MiniMatch key={match.id} match={match} onOpen={onOpen} />)}
            </ul>
          )
          : isReady
            ? <p className="rail-card__empty">{t.rightRail.noMatches}</p>
            : <div className="rail-card__body"><Skeleton rows={3} height={34} /></div>}
      </section>

      {/* Which league it is beside the list depends on who plays today; asked for before that is known, it would be asked for twice. */}
      {tableCode && <TableCard leagueCode={tableCode} onNavigate={onNavigate} />}
    </div>
  )
}

function MiniMatch({ match, onOpen }: { match: Match; onOpen: (match: Match) => void }) {
  const { t } = useI18n()
  const isHidden = useSpoilers().isHidden(match)
  const live = isInPlay(match.status)
  const when = match.status === 'Live' ? match.clock ?? t.status.liveShort
    : match.status === 'HalfTime' ? t.status.halfTimeShort
    : formatKickoff(match, t)

  return (
    <li>
      <button className={live ? 'mini-match mini-match--live' : 'mini-match'} onClick={() => onOpen(match)}>
        <span className={live ? 'mini-match__time mini-match__time--live' : 'mini-match__time'}>{when}</span>
        <span className="mini-match__teams">
          {([[match.homeTeam, match.score?.home], [match.awayTeam, match.score?.away]] as const).map(([team, goals]) => (
            <span key={team.id} className="mini-match__side">
              <TeamLogo team={team} size={18} />
              <span className="mini-match__name">{team.shortName}</span>
              {goals !== undefined && <span className="mini-match__score">{isHidden ? <HiddenScore /> : goals}</span>}
            </span>
          ))}
        </span>
      </button>
    </li>
  )
}

function TableCard({ leagueCode, onNavigate }: { leagueCode: string; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const standings = useFetch(`standings/${leagueCode}`, signal => getStandings(leagueCode, signal))
  const group = standings.data?.groups[0]
  if (standings.error || (standings.data && (!group || group.rows.length === 0))) return null

  return (
    <section className="rail-card" aria-label={t.leagues.standings}>
      <header className="rail-card__head">
        <h2 className="rail-card__title-truncate">
          <LeagueLogo code={leagueCode} size={18} />
          <span>{standings.data?.leagueName ?? t.leagues.standings}</span>
        </h2>
      </header>
      <div className="rail-card__body">
        {group ? <MiniTable group={group} leagueCode={leagueCode} limit={6} onNavigate={onNavigate} /> : <Skeleton rows={6} height={30} />}
      </div>
      <button className="card-foot card-foot--quiet" onClick={() => onNavigate({ view: 'league', leagueCode })}>{t.rightRail.fullTable} <ChevronRightIcon size={16} /></button>
    </section>
  )
}
