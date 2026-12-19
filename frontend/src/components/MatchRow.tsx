import { memo } from 'react'
import type { Match, Team } from '../api/types'
import { isInPlay } from '../api/types'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { formatTime } from '../time'
import { TeamLogo } from './common'
import { OddsStrip } from './Odds'

/** "HT", "FT" and the like; nothing before kickoff, and a live match shows its minute instead. */
function statusLabel(status: Match['status'], t: Dictionary): string {
  switch (status) {
    case 'HalfTime': return t.status.halfTimeShort
    case 'Finished': return t.status.fullTimeShort
    case 'Postponed': return t.status.postponedShort
    case 'Cancelled': return t.status.cancelledShort
    default: return ''
  }
}

function TeamName({ team, align, outcome }: { team: Team; align: 'home' | 'away'; outcome?: 'won' | 'lost' }) {
  const classes = ['team', `team--${align}`, outcome && `team--${outcome}`].filter(Boolean).join(' ')
  return (
    <span className={classes} title={team.name}>
      <TeamLogo team={team} size={20} />
      <span className="team__name team__name--full">{team.name}</span>
      <span className="team__name team__name--short">{team.shortName}</span>
    </span>
  )
}

interface Props {
  match: Match
  justScored: boolean
  showOdds: boolean
  onOpen?: () => void
  onNavigate?: (route: Route) => void
}

export const MatchRow = memo(function MatchRow({ match, justScored, showOdds, onOpen, onNavigate }: Props) {
  const { t } = useI18n()
  const live = isInPlay(match.status)
  const finished = match.status === 'Finished' && match.score !== null
  const homeOutcome = finished && match.score
    ? match.score.home > match.score.away ? 'won' : match.score.home < match.score.away ? 'lost' : undefined
    : undefined
  const awayOutcome = finished && match.score
    ? match.score.away > match.score.home ? 'won' : match.score.away < match.score.home ? 'lost' : undefined
    : undefined
  const minute = match.status === 'Live' ? (match.clock ?? t.status.liveShort) : statusLabel(match.status, t)
  const handleClick = () => {
    if (onOpen) onOpen()
    else onNavigate?.({ view: 'match', leagueCode: match.leagueCode, matchId: match.id })
  }

  return (
    <li>
      <button
        className={['match', live && 'match--live', match.status !== 'Scheduled' && 'match--started', justScored && 'match--goal'].filter(Boolean).join(' ')}
        onClick={handleClick}
      >
        <span className="match__time">{formatTime(match.kickoff)}</span>
        <span className="match__minute">
          {match.status === 'Live' && <span className="pulse" aria-hidden />}
          {minute}
        </span>
        <TeamName team={match.homeTeam} align="home" outcome={homeOutcome} />
        <span className="match__score" aria-label={match.score ? t.matchList.score(match.score.home, match.score.away) : t.matchList.notStarted}>
          {match.score ? `${match.score.home} - ${match.score.away}` : '-'}
        </span>
        <TeamName team={match.awayTeam} align="away" outcome={awayOutcome} />
        {/* Prices are for what is still to come: once the match has kicked off they are history. */}
        {showOdds && match.status === 'Scheduled' && match.odds && <OddsStrip odds={match.odds} className="match__odds" />}
        {justScored && <span className="match__goal-badge">{t.matchList.goal}</span>}
      </button>
    </li>
  )
})
