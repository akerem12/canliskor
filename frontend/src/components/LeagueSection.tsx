import { memo, useId } from 'react'
import type { LeagueMatches, Match } from '../api/types'
import { FavoriteButton } from '../favorites/FavoriteButton'
import { leaguePlace } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { LeagueLogo } from './common'
import { ChevronDownIcon, TableIcon } from './Icons'
import { MatchRow } from './MatchRow'

interface Props {
  league: LeagueMatches
  recentGoals: ReadonlySet<string>
  showOdds: boolean
  collapsed: boolean
  onToggle: (leagueCode: string) => void
  onOpen: (match: Match) => void
  onNavigate: (route: Route) => void
}

/** A goal in another league changes nothing here. */
const looksTheSame = (before: Props, now: Props) =>
  before.league === now.league && before.showOdds === now.showOdds && before.collapsed === now.collapsed
  && before.onToggle === now.onToggle && before.onOpen === now.onOpen && before.onNavigate === now.onNavigate
  && now.league.matches.every(match => before.recentGoals.has(match.id) === now.recentGoals.has(match.id))

export const LeagueSection = memo(function LeagueSection({
  league, recentGoals, showOdds, collapsed, onToggle, onOpen, onNavigate,
}: Props) {
  const { t, language } = useI18n()
  const listId = useId()
  const place = leaguePlace(league.code, language)
  const toggleLabel = `${league.name}: ${collapsed ? t.matchList.expand : t.matchList.collapse}`
  const open = () => onNavigate({ view: 'league', leagueCode: league.code })

  return (
    <section className="league" aria-label={league.name}>
      <header className="league__header">
        <h2>
          <LeagueLogo code={league.code} size={22} />
          <button className="league__name" onClick={open}>{league.name}</button>
          {place && <span className="league__place">{place}</span>}
          <FavoriteButton league={{ code: league.code, name: league.name }} />
        </h2>
        <div className="league__meta">
          <button className="iconbutton" aria-label={t.matchList.standingsOf(league.name)} title={t.leagues.standings} onClick={open}>
            <TableIcon size={18} />
          </button>
          <button
            className="iconbutton league__toggle"
            aria-expanded={!collapsed}
            aria-controls={listId}
            aria-label={toggleLabel}
            title={toggleLabel}
            onClick={() => onToggle(league.code)}
          >
            <ChevronDownIcon size={18} />
          </button>
        </div>
      </header>
      <ul className="league__matches" id={listId} hidden={collapsed}>
        {!collapsed && league.matches.map(match => (
          <MatchRow
            key={match.id}
            match={match}
            justScored={recentGoals.has(match.id)}
            showOdds={showOdds}
            onOpen={onOpen}
          />
        ))}
      </ul>
    </section>
  )
}, looksTheSame)
