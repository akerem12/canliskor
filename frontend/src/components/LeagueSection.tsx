import { memo, useState } from 'react'
import type { LeagueMatches } from '../api/types'
import { isInPlay } from '../api/types'
import { FavoriteButton } from '../favorites/FavoriteButton'
import { useI18n } from '../i18n/useI18n'
import { countryFlagUrl } from '../leagueCountry'
import type { Route } from '../route'
import { formatTime } from '../time'
import { ChevronDownIcon, GlobeIcon } from './Icons'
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
  const [collapsed, setCollapsed] = useState(false)
  const showFlag = flagUrl && failedFlag !== flagUrl
  const hasLive = league.matches.some(match => isInPlay(match.status))

  return (
    <section className={collapsed ? 'league league--collapsed' : 'league'}>
      <header className="league__header">
        <h2>
          {showFlag
            ? <img className="league__icon" src={flagUrl} alt="" width={16} height={16} loading="lazy" onError={() => setFailedFlag(flagUrl)} />
            : <GlobeIcon size={15} className="league__icon" />}
          <button className="league__name" onClick={() => onNavigate({ view: 'league', leagueCode: league.code })} title={t.matchList.tableAndTeams}>
            {league.name}
          </button>
          <FavoriteButton league={{ code: league.code, name: league.name }} />
          {hasLive && <span className="pulse league__live-dot" aria-hidden />}
          <span className="league__count">{t.matchList.matchCount(league.matches.length)}</span>
        </h2>
        <div className="league__meta">
          <span className="league__updated" title={t.matchList.fetchedTitle}>
            {t.common.updated(formatTime(league.lastUpdatedUtc))}
          </span>
          <button
            type="button"
            className={collapsed ? 'league__toggle league__toggle--collapsed' : 'league__toggle'}
            aria-expanded={!collapsed}
            aria-label={collapsed ? t.matchList.expand : t.matchList.collapse}
            title={collapsed ? t.matchList.expand : t.matchList.collapse}
            onClick={() => setCollapsed(value => !value)}
          >
            <ChevronDownIcon size={15} />
          </button>
        </div>
      </header>
      {!collapsed && (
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
      )}
    </section>
  )
})
