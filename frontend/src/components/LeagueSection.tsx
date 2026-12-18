import { memo, useState } from 'react'
import type { LeagueMatches } from '../api/types'
import { FavoriteButton } from '../favorites/FavoriteButton'
import { useI18n } from '../i18n/useI18n'
import { countryFlagUrl } from '../leagueCountry'
import type { Route } from '../route'
import { formatTime } from '../time'
import { MatchRow } from './MatchRow'

interface Props {
  league: LeagueMatches
  recentGoals: ReadonlySet<string>
  showOdds: boolean
  onNavigate: (route: Route) => void
}

export const LeagueSection = memo(function LeagueSection({ league, recentGoals, showOdds, onNavigate }: Props) {
  const { t } = useI18n()
  const flagUrl = countryFlagUrl(league.code)
  const [failedFlag, setFailedFlag] = useState<string | null>(null)
  const showFlag = flagUrl && failedFlag !== flagUrl

  return (
    <section className="league">
      <header className="league__header">
        <h2>
          {showFlag
            ? <img className="league__icon" src={flagUrl} alt="" width={16} height={16} loading="lazy" onError={() => setFailedFlag(flagUrl)} />
            : <span className="league__icon" aria-hidden>🌍</span>}
          <button className="league__name" onClick={() => onNavigate({ view: 'league', leagueCode: league.code })} title={t.matchList.tableAndTeams}>
            {league.name}
          </button>
          <FavoriteButton league={{ code: league.code, name: league.name }} />
        </h2>
        <span className="league__updated" title={t.matchList.fetchedTitle}>
          {t.common.updated(formatTime(league.lastUpdatedUtc))}
        </span>
      </header>
      <ul className="league__matches">
        {league.matches.map(match => (
          <MatchRow
            key={match.id}
            match={match}
            justScored={recentGoals.has(match.id)}
            showOdds={showOdds}
            onNavigate={onNavigate}
          />
        ))}
      </ul>
    </section>
  )
})
