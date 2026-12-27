import type { Match, MatchEvent, Score } from '../api/types'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import { assistOf, isGoal, shortPlayerName, withRunningScore } from '../matchEvents'
import { PlayerName } from '../players/PlayerName'
import { formatTime } from '../time'
import { OwnGoalMark, TeamLogo } from './common'
import { BallIcon, CloseIcon, SubArrowsIcon } from './Icons'

/** Everything that happened, the two sides left and right of the minutes. */
export function Events({ events: all, match }: { events: MatchEvent[]; match: Match }) {
  const { t } = useI18n()
  const events = all.filter(e => e.type !== 'PenaltyAwarded' && e.type !== 'PenaltyCancelled')

  return (
    <section className="overview__card" aria-label={t.match.eventsLabel}>
      <header className="overview__head">
        <h3>{t.match.events}</h3>
      </header>
      {events.length === 0 ? (
        <p className="detail__empty">
          {match.status === 'Scheduled' ? t.match.eventsLater(formatTime(match.kickoff)) : t.match.noEvents}
        </p>
      ) : (
        <ol className="events">
          {withRunningScore(events).map(({ event, score }, i) => (
            <EventRow key={`${event.type}-${event.side}-${event.clock}-${event.playerId ?? event.player ?? ''}-${i}`} event={event} score={score} leagueCode={match.leagueCode} />
          ))}
        </ol>
      )}
    </section>
  )
}

function EventRow({ event, score, leagueCode }: { event: MatchEvent; score: Score; leagueCode: string }) {
  const side = event.side === 'Home' ? 'home' : 'away'
  return (
    <li className={`event event--${side}${isGoal(event) ? ' event--goal' : ''}`}>
      <span className="event__clock">{event.clock}</span>
      <span className="event__content">
        <EventIcon type={event.type} />
        <span className="event__text">
          <EventText event={event} leagueCode={leagueCode} />
        </span>
        {isGoal(event) && <span className="event__score">{score.home} - {score.away}</span>}
      </span>
    </li>
  )
}

function EventIcon({ type }: { type: MatchEvent['type'] }) {
  const { t } = useI18n()

  switch (type) {
    case 'YellowCard':
      return <span className="card card--yellow" role="img" aria-label={t.match.yellowCard} />
    case 'RedCard':
      return <span className="card card--red" role="img" aria-label={t.match.redCard} />
    case 'Substitution':
      return <span className="event__icon event__icon--sub" role="img" aria-label={t.match.substitution}><SubArrowsIcon size={14} /></span>
    case 'OwnGoal':
      return <OwnGoalMark />
    case 'PenaltyMissed':
      return <span className="event__icon" role="img" aria-label={t.match.penaltyMissed}><CloseIcon size={13} className="event__miss-icon" /></span>
    default:
      return <span className="event__icon event__icon--goal" role="img" aria-label={t.match.goal}><BallIcon size={14} /></span>
  }
}

function EventText({ event, leagueCode }: { event: MatchEvent; leagueCode: string }) {
  const { t } = useI18n()
  const player = <PlayerName leagueCode={leagueCode} playerId={event.playerId} name={event.player ?? t.match.unknownPlayer} />
  const assist = assistOf(event)

  switch (event.type) {
    case 'Substitution':
      return (
        <>
          <span className="event__in"><span aria-hidden>▲</span> {player}</span>
          {event.relatedPlayer && (
            <span className="event__out">
              <span aria-hidden>▼</span> <PlayerName leagueCode={leagueCode} playerId={event.relatedPlayerId} name={event.relatedPlayer} />
            </span>
          )}
        </>
      )
    case 'PenaltyGoal':
      return <span className="event__player">{player} <span className="event__note">{t.match.penalty}</span></span>
    case 'PenaltyMissed':
      return <span className="event__player">{player} <span className="event__note">{t.match.penaltyMissed}</span></span>
    case 'OwnGoal':
      return <span className="event__player">{player} <span className="event__note event__note--own-goal" title={t.lineups.ownGoal}>{t.match.ownGoal}</span></span>
    case 'Goal':
      return (
        <>
          <span className="event__player">{player}</span>
          {assist && (
            <span className="event__assist">
              <span className="assist-badge" role="img" aria-label={t.match.assist} title={t.match.assist}>A</span>
              <PlayerName leagueCode={leagueCode} playerId={assist.playerId} name={assist.name} />
            </span>
          )}
        </>
      )
    default:
      return <span className="event__player">{player}</span>
  }
}

/** What stands at the end of a line: a card's or a missed penalty's name, for a goal the score it made. */
function momentEnd(event: MatchEvent, score: Score, t: Dictionary): string {
  switch (event.type) {
    case 'YellowCard': return t.match.yellowCard
    case 'RedCard': return t.match.redCard
    case 'PenaltyMissed': return t.match.penaltyMissed
    default: return t.matchList.score(score.home, score.away)
  }
}

/** Goals, cards and missed penalties in little room, the latest on top. */
export function Moments({ events, match }: { events: MatchEvent[]; match: Match }) {
  const { t } = useI18n()
  const moments = withRunningScore(events)
    .filter(({ event }) => isGoal(event) || event.type === 'YellowCard' || event.type === 'RedCard' || event.type === 'PenaltyMissed')
    .reverse()
  if (moments.length === 0) return <p className="quick__text">{t.quick.noMoments}</p>

  return (
    <ol className="moments" aria-label={t.match.eventsLabel}>
      {moments.map(({ event, score }, i) => {
        const team = event.side === 'Home' ? match.homeTeam : match.awayTeam
        const name = event.player ?? t.match.unknownPlayer
        const assist = assistOf(event)
        const note = event.type === 'PenaltyGoal' ? t.match.penaltyTitle
          : event.type === 'OwnGoal' ? t.lineups.ownGoal
          : assist ? `${t.match.assist}: ${shortPlayerName(assist.name)}` : null
        return (
          <li key={`${event.type}-${event.clock}-${event.playerId ?? event.player ?? ''}-${moments.length - i}`} className="moment">
            <span className="moment__clock">{event.clock}</span>
            <span className="moment__icon"><EventIcon type={event.type} /></span>
            <span className="moment__who">
              <TeamLogo team={team} size={16} />
              <span className="visually-hidden">{team.shortName}: </span>
              <span className="moment__name">
                <PlayerName leagueCode={match.leagueCode} playerId={event.playerId} name={name} label={shortPlayerName(name)} />
                {note && <span className="moment__note">{note}</span>}
              </span>
            </span>
            <span className={isGoal(event) ? 'moment__end moment__end--goal' : 'moment__end'}>{momentEnd(event, score, t)}</span>
          </li>
        )
      })}
    </ol>
  )
}
