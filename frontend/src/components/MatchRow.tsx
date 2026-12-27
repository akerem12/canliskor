import { memo } from 'react'
import { MatchAlertButton } from '../alerts/AlertControls'
import type { Match, Team } from '../api/types'
import { isInPlay } from '../api/types'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import { formatTime } from '../time'
import { TeamLogo } from './common'
import { OddsStrip } from './Odds'

/** The minute of a live match, the time of one to come, and for the others how it stands with them. */
function whenText(match: Match, t: Dictionary): string {
  switch (match.status) {
    case 'Live': return match.clock ?? t.status.liveShort
    case 'HalfTime': return t.status.halfTimeShort
    case 'Finished': return t.status.fullTimeShort
    case 'Postponed': return t.status.postponed
    case 'Cancelled': return t.status.cancelled
    default: return formatTime(match.kickoff)
  }
}

function Side({ team, className, lost }: { team: Team; className: string; lost: boolean }) {
  return (
    <span className={lost ? `${className} match__side--lost` : className} title={team.name}>
      <TeamLogo team={team} size={22} />
      <span className="team__name team__name--full">{team.name}</span>
      <span className="team__name team__name--short">{team.shortName}</span>
    </span>
  )
}

interface Props {
  match: Match
  justScored: boolean
  showOdds: boolean
  /** The one shown beside the list. */
  selected?: boolean
  onSelect: (match: Match) => void
}

/** One match of a list, and beside it, as a button of its own, the bell for its notifications. */
export const MatchRow = memo(function MatchRow({ match, justScored, showOdds, selected = false, onSelect }: Props) {
  const { t } = useI18n()
  const { score } = match
  const live = isInPlay(match.status)
  const lead = match.status === 'Finished' && score ? score.home - score.away : 0

  return (
    <li className={['row', live && 'row--live', selected && 'row--selected', justScored && 'row--goal'].filter(Boolean).join(' ')}>
      <button className="match" data-match={match.id} aria-current={selected || undefined} onClick={() => onSelect(match)}>
        <span className="match__when">
          {live && <span className="pulse" aria-hidden />}
          {whenText(match, t)}
        </span>
        <Side team={match.homeTeam} className="match__home" lost={lead < 0} />
        {score && <span className="visually-hidden">{t.matchList.score(score.home, score.away)}</span>}
        {score && <span className="match__goals match__goals--home" aria-hidden>{score.home}</span>}
        <span className="match__dash" aria-hidden>{score ? '-' : '–'}</span>
        {score && <span className="match__goals match__goals--away" aria-hidden>{score.away}</span>}
        <Side team={match.awayTeam} className="match__away" lost={lead > 0} />
        {/* Prices are for what is still to come: once the match has kicked off they are history. */}
        {showOdds && match.status === 'Scheduled' && match.odds && <OddsStrip odds={match.odds} className="match__odds" />}
      </button>
      {justScored && <span className="match__goal" aria-hidden>{t.matchList.goal}</span>}
      <span className="row__bell"><MatchAlertButton match={match} /></span>
    </li>
  )
})
