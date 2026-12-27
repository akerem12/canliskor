import { memo } from 'react'
import type { LeagueMatches, Match } from '../api/types'
import { isInPlay } from '../api/types'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { LeagueLogo, TeamLogo } from './common'

interface Props {
  leagues: LeagueMatches[]
  recentGoals: ReadonlySet<string>
  onNavigate: (route: Route) => void
}

interface CardProps {
  leagueName: string
  leagueCode: string
  match: Match
  justScored: boolean
  onNavigate: (route: Route) => void
}

/** Remembered: on a Saturday there are dozens, and every change of a score is one card's. */
const SpotlightCard = memo(function SpotlightCard({ leagueCode, leagueName, match, justScored, onNavigate }: CardProps) {
  const { t } = useI18n()
  const clock = match.status === 'HalfTime' ? t.status.halfTimeShort : (match.clock ?? t.status.liveShort)
  return (
    <button
      className={justScored ? 'spotlight__card spotlight__card--goal' : 'spotlight__card'}
      onClick={() => onNavigate({ view: 'match', leagueCode: match.leagueCode, matchId: match.id })}
    >
      <div className="spotlight__meta">
        <span className="spotlight__league">
          <LeagueLogo code={leagueCode} size={15} />
          <span>{leagueName}</span>
        </span>
        <span className="spotlight__clock">
          {match.status === 'Live' && <span className="pulse" aria-hidden />}
          {clock}
        </span>
      </div>
      <div className="spotlight__teams">
        <div className="spotlight__team">
          <TeamLogo team={match.homeTeam} size={22} />
          <span className="spotlight__name">{match.homeTeam.shortName}</span>
          <strong className="spotlight__score">{match.score?.home ?? 0}</strong>
        </div>
        <div className="spotlight__team">
          <TeamLogo team={match.awayTeam} size={22} />
          <span className="spotlight__name">{match.awayTeam.shortName}</span>
          <strong className="spotlight__score">{match.score?.away ?? 0}</strong>
        </div>
      </div>
      {justScored && <span className="spotlight__goal-tag">{t.matchList.goal}</span>}
    </button>
  )
})

/** Horizontal broadcast strip showcasing matches currently in play. Returns null when no match is live. */
export function LiveSpotlight({ leagues, recentGoals, onNavigate }: Props) {
  const { t } = useI18n()

  const liveItems = leagues.flatMap(league =>
    league.matches
      .filter(match => isInPlay(match.status))
      .map(match => ({ leagueName: league.name, leagueCode: league.code, match })),
  )

  if (liveItems.length === 0) return null

  return (
    <section className="spotlight" aria-label={t.spotlight.title}>
      <header className="spotlight__head">
        <span className="pulse" aria-hidden />
        <h2>{t.spotlight.title}</h2>
        <span className="spotlight__count">{liveItems.length}</span>
      </header>
      <div className="spotlight__track">
        {liveItems.map(item => (
          <SpotlightCard key={item.match.id} {...item} justScored={recentGoals.has(item.match.id)} onNavigate={onNavigate} />
        ))}
      </div>
    </section>
  )
}
