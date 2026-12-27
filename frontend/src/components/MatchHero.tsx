import type { ReactNode } from 'react'
import type { Match, Team } from '../api/types'
import { isInPlay } from '../api/types'
import { useI18n } from '../i18n/useI18n'
import { formatMatchDate, formatTime } from '../time'
import { LeagueMark, TeamLogo } from './common'
import { ChevronRightIcon, MapPinIcon } from './Icons'

/** The stands of a stadium seen from the pitch: rims, rows of seats and the lights along the roof. Only decoration. */
function Stands() {
  const rows = [0, 1, 2, 3, 4, 5]
  return (
    <svg className="stadium__stands" viewBox="0 0 360 220" preserveAspectRatio="xMidYMin slice" fill="none" aria-hidden>
      <path d="M-20 42Q180 126 380 42M-20 50Q180 134 380 50" stroke="#ff8a92" strokeOpacity="0.4" />
      <path d="M-20 46Q180 130 380 46" stroke="#fff" strokeOpacity="0.55" strokeWidth="3" strokeDasharray="5 6" strokeLinecap="round" pathLength="420" />
      {rows.map(row => (
        <path key={row} d={`M-20 ${68 + row * 13}Q180 ${156 + row * 15} 380 ${68 + row * 13}`} stroke="#ffb3b9" strokeOpacity={0.2 - row * 0.022} strokeWidth="1.6" strokeDasharray="1.5 4.5" />
      ))}
      <path d="M-20 158Q180 262 380 158" stroke="#ff8a92" strokeOpacity="0.22" />
    </svg>
  )
}

interface Props {
  match: Match
  leagueName: string
  /** The stadium, if known. */
  venue?: string | null
  /** The size of the crests. */
  crest?: number
  /** Before the league's name. */
  before?: ReactNode
  /** At the end of the first line. */
  actions?: ReactNode
  onOpenLeague?: () => void
  onOpenTeam?: (teamId: string) => void
  children?: ReactNode
}

/** The head of a match: its league, both teams, the score or the time it starts, how it stands with it, and where it is played. */
export function MatchHero({ match, leagueName, venue, crest = 54, before, actions, onOpenLeague, onOpenTeam, children }: Props) {
  const { t } = useI18n()
  const live = isInPlay(match.status)
  const status = {
    Scheduled: formatMatchDate(match.kickoff, t),
    Live: match.clock ?? t.status.live,
    HalfTime: t.status.halfTime,
    Finished: t.status.fullTime,
    Postponed: t.status.postponed,
    Cancelled: t.status.cancelled,
  }[match.status]
  const league = <><LeagueMark code={match.leagueCode} size={18} /><span>{leagueName}</span></>

  return (
    <div className="stadium">
      <Stands />
      <div className="stadium__top">
        {before}
        {onOpenLeague
          ? <button className="stadium__league" onClick={onOpenLeague}>{league}<ChevronRightIcon size={14} /></button>
          : <span className="stadium__league">{league}</span>}
        {actions}
      </div>
      <div className="stadium__teams">
        <HeroTeam team={match.homeTeam} crest={crest} onOpen={onOpenTeam} />
        <div className="stadium__center">
          {match.score
            ? <span className="stadium__score">{match.score.home}<i>-</i>{match.score.away}</span>
            : <span className="stadium__score stadium__score--time">{formatTime(match.kickoff)}</span>}
          <span className="stadium__status">
            {live && <span className="pulse" aria-hidden />}
            {status}
          </span>
        </div>
        <HeroTeam team={match.awayTeam} crest={crest} onOpen={onOpenTeam} />
      </div>
      <p className="stadium__venue">
        {venue && <><MapPinIcon size={14} /><span className="visually-hidden">{t.info.venue}: </span>{venue}</>}
      </p>
      {children}
    </div>
  )
}

function HeroTeam({ team, crest, onOpen }: { team: Team; crest: number; onOpen?: (teamId: string) => void }) {
  const { t } = useI18n()
  const content = <><TeamLogo team={team} size={crest} /><span>{team.name}</span></>
  return onOpen
    ? <button className="stadium__team" onClick={() => onOpen(team.id)} title={t.match.teamTitle(team.name)}>{content}</button>
    : <span className="stadium__team">{content}</span>
}
