import type { LeagueMatches, Match } from '../api/types'
import { isInPlay } from '../api/types'
import { useI18n } from '../i18n/useI18n'
import { countryFlagUrl } from '../leagueCountry'
import type { Route } from '../route'
import { TeamLogo } from './common'
import { GlobeIcon } from './Icons'

interface Props {
  leagues: LeagueMatches[]
  recentGoals: ReadonlySet<string>
  onNavigate: (route: Route) => void
}

interface SpotlightItem {
  leagueName: string
  leagueCode: string
  match: Match
}

/** Horizontal broadcast strip showcasing matches currently in play. Returns null when no match is live. */
export function LiveSpotlight({ leagues, recentGoals, onNavigate }: Props) {
  const { t } = useI18n()

  const liveItems: SpotlightItem[] = leagues.flatMap(league =>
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
        {liveItems.map(({ leagueCode, leagueName, match }) => {
          const flag = countryFlagUrl(leagueCode)
          const clock = match.status === 'HalfTime' ? t.status.halfTimeShort : (match.clock ?? t.status.liveShort)
          const goalFlash = recentGoals.has(match.id)
          return (
            <button
              key={match.id}
              className={goalFlash ? 'spotlight__card spotlight__card--goal' : 'spotlight__card'}
              onClick={() => onNavigate({ view: 'match', leagueCode: match.leagueCode, matchId: match.id })}
            >
              <div className="spotlight__meta">
                <span className="spotlight__league">
                  {flag
                    ? <img src={flag} alt="" width={13} height={13} loading="lazy" />
                    : <GlobeIcon size={12} />}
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
              {goalFlash && <span className="spotlight__goal-tag">{t.matchList.goal}</span>}
            </button>
          )
        })}
      </div>
    </section>
  )
}
