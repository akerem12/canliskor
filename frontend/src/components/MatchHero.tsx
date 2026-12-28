import { useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import type { Match, Score, Team } from '../api/types'
import { isInPlay } from '../api/types'
import { useI18n } from '../i18n/useI18n'
import { useSpoilers } from '../spoilers'
import { formatKickoff, formatMatchDate, isTimeSet } from '../time'
import { LeagueLogo, TeamLogo } from './common'
import { ChevronRightIcon, EyeIcon, MapPinIcon } from './Icons'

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
  /** Before the league's name. */
  before?: ReactNode
  /** At the end of the first line. */
  actions?: ReactNode
  onOpenLeague?: () => void
  onOpenTeam?: (teamId: string) => void
  children?: ReactNode
}

/** The head of a match: its league, both teams, the score or the time it starts, how it stands with it, and where it is played. */
export function MatchHero({ match, leagueName, venue, before, actions, onOpenLeague, onOpenTeam, children }: Props) {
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
  const league = <><LeagueLogo code={match.leagueCode} size={18} /><span>{leagueName}</span></>

  return (
    <div className="stadium">
      <h2 className="visually-hidden">{t.match.versus(match.homeTeam.name, match.awayTeam.name)}</h2>
      <Stands />
      <div className="stadium__top">
        {before}
        {onOpenLeague
          ? <button className="stadium__league" onClick={onOpenLeague}>{league}<ChevronRightIcon size={14} /></button>
          : <span className="stadium__league">{league}</span>}
        {actions}
      </div>
      <div className="stadium__teams">
        <HeroTeam team={match.homeTeam} onOpen={onOpenTeam} />
        <div className="stadium__center">
          {match.score
            ? <HeroScore match={match} score={match.score} />
            : <span className={isTimeSet(match) ? 'stadium__score stadium__score--time' : 'stadium__score stadium__score--open'}>{formatKickoff(match, t)}</span>}
          <span className="stadium__status">
            {live && <span className="pulse" aria-hidden />}
            {status}
          </span>
        </div>
        <HeroTeam team={match.awayTeam} onOpen={onOpenTeam} />
      </div>
      <p className="stadium__venue">
        {venue && <><MapPinIcon size={14} /><span className="visually-hidden">{t.info.venue}: </span>{venue}</>}
      </p>
      {children}
    </div>
  )
}

/** The score, or for whoever hides scores a button that shows this one. */
function HeroScore({ match, score }: { match: Match; score: Score }) {
  const { t } = useI18n()
  const { isHidden, reveal } = useSpoilers()
  const [isAsked, setIsAsked] = useState(false)
  const scoreRef = useRef<HTMLSpanElement>(null)
  // The button is gone then; whoever pressed it with the keyboard or listens would be left at the top of the page.
  useEffect(() => {
    if (isAsked) scoreRef.current?.focus({ preventScroll: true })
  }, [isAsked])

  return isHidden(match) ? (
    <button className="stadium__reveal" onClick={() => { reveal(match.id); setIsAsked(true) }}><EyeIcon size={16} />{t.spoilers.show}</button>
  ) : (
    <span className="stadium__score" ref={scoreRef} tabIndex={isAsked ? -1 : undefined}>{score.home}<i>-</i>{score.away}</span>
  )
}

function HeroTeam({ team, onOpen }: { team: Team; onOpen?: (teamId: string) => void }) {
  const { t } = useI18n()
  const content = <><TeamLogo team={team} size={64} /><span>{team.name}</span></>
  return onOpen
    ? <button className="stadium__team" onClick={() => onOpen(team.id)} title={t.match.teamTitle(team.name)}>{content}</button>
    : <span className="stadium__team">{content}</span>
}
