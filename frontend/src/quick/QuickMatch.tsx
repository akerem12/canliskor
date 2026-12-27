import { useId, useState } from 'react'
import { MatchAlertButton } from '../alerts/AlertControls'
import { getStandings } from '../api/http'
import type { Match, MatchDetail } from '../api/types'
import { useFetch } from '../api/useFetch'
import { EmptyState, Skeleton } from '../components/common'
import { AlertTriangleIcon, ArrowRightIcon, BarChartIcon, ChevronRightIcon } from '../components/Icons'
import { Moments } from '../components/MatchEvents'
import { MatchHero } from '../components/MatchHero'
import { Stats, StatBars } from '../components/MatchStats'
import { MiniTable } from '../components/MiniTable'
import { OddsBoard } from '../components/Odds'
import { TabBar } from '../components/TabBar'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import type { WatchMatch } from '../live/useLiveScores'
import { useMatchDetail } from '../live/useMatchDetail'
import { summaryStats } from '../matchStats'
import { useShowOdds } from '../oddsPreference'
import type { Route } from '../route'
import { formatTime } from '../time'
import type { MatchRef } from './selection'

const tabs = ['summary', 'stats', 'standings'] as const
type Tab = (typeof tabs)[number]

const notWatching: WatchMatch = () => () => {}

export interface QuickMatchProps {
  selected: MatchRef
  /** The match as the list has it, or as it was when it was chosen. */
  match: Match | undefined
  /** True if the list still has it: then it is what is kept current. */
  isListed: boolean
  leagueName: string | undefined
  /** The visitor's own choice. A suggested match is loaded once, but not followed live until they turn to it. */
  isPicked: boolean
  watchMatch: WatchMatch
  onEngage?: () => void
  onNavigate: (route: Route) => void
}

/** One match without leaving the list: the score, what happened, the figures and the table, and the way to its page. */
export function QuickMatch({ selected, match: known, isListed, leagueName, isPicked, watchMatch, onEngage, onNavigate }: QuickMatchProps) {
  const { t } = useI18n()
  const idPrefix = useId()
  const { leagueCode, matchId } = selected
  const { detail, error, retry } = useMatchDetail(leagueCode, matchId, isListed ? known : undefined, isPicked ? watchMatch : notWatching)
  // Stays open from one match to the next: whoever compares statistics wants to see those.
  const [tab, setTab] = useState<Tab>('summary')
  const match = isListed ? known : detail?.match ?? known
  const summary = detail && match?.score ? summaryStats(detail.stats) : []

  return (
    <div className="quick" onPointerDown={onEngage} onFocus={onEngage}>
      <section className="quick__card" aria-label={match ? t.match.versus(match.homeTeam.name, match.awayTeam.name) : t.quick.title}>
        {match
          ? (
            <MatchHero
              match={match}
              leagueName={leagueName ?? leagueCode}
              venue={detail?.info?.venue ?? match.venue}
              actions={<MatchAlertButton match={match} />}
              onOpenLeague={() => onNavigate({ view: 'league', leagueCode })}
              onOpenTeam={teamId => onNavigate({ view: 'team', leagueCode, teamId })}
            />
          )
          : !error && <div className="quick__body"><Skeleton rows={4} height={24} /></div>}
        <TabBar
          ariaLabel={t.match.sections}
          options={tabs.map(id => ({ id, label: t.quick.tabs[id] }))}
          active={tab}
          onChange={setTab}
          idPrefix={idPrefix}
        />
        <div
          role="tabpanel"
          id={`${idPrefix}-panel-${tab}`}
          aria-labelledby={`${idPrefix}-tab-${tab}`}
          className={tab === 'standings' ? 'quick__body quick__body--table' : 'quick__body'}
        >
          {tab === 'standings'
            ? <Table leagueCode={leagueCode} match={match} onNavigate={onNavigate} />
            : !detail || !match
              ? error
                ? <EmptyState icon={<AlertTriangleIcon size={26} />} title={t.match.cantLoad} hint={t.match.cantLoadHint} onRetry={retry} />
                : <Skeleton rows={3} height={34} />
              : tab === 'summary'
                ? <Summary detail={detail} match={match} />
                : detail.stats.length > 0
                  ? <Stats stats={detail.stats} />
                  : <p className="quick__text">{match.status === 'Scheduled' ? t.match.statsLater : t.quick.noStats}</p>}
        </div>
        <button className="card-foot" onClick={() => onNavigate({ view: 'match', leagueCode, matchId })}>{t.quick.open} <ArrowRightIcon size={16} /></button>
      </section>

      {tab === 'summary' && summary.length > 0 && (
        <section className="quick__card" aria-label={t.quick.statsTitle}>
          <h3 className="quick__title">{t.quick.statsTitle}</h3>
          <StatBars stats={summary} />
          <button className="card-foot" onClick={() => setTab('stats')}>{t.quick.allStats} <ChevronRightIcon size={16} /></button>
        </section>
      )}
      {detail && <p className="quick__updated">{t.common.updated(formatTime(detail.lastUpdatedUtc))}</p>}
    </div>
  )
}

/** Why there is nothing to tell yet, or never will be. */
function quietText(match: Match, t: Dictionary): string | null {
  switch (match.status) {
    case 'Scheduled': return t.match.eventsLater(formatTime(match.kickoff))
    case 'Postponed': return t.quick.postponed
    case 'Cancelled': return t.quick.cancelled
    default: return null
  }
}

function Summary({ detail, match }: { detail: MatchDetail; match: Match }) {
  const { t } = useI18n()
  const { showOdds } = useShowOdds()
  const quiet = quietText(match, t)
  if (quiet === null) return <Moments events={detail.events} match={match} />

  return (
    <>
      <p className="quick__text">{quiet}</p>
      {showOdds && match.status === 'Scheduled' && match.odds && <OddsBoard odds={match.odds} match={match} />}
    </>
  )
}

/** The competition's table with both teams marked; in a group stage only their groups. */
function Table({ leagueCode, match, onNavigate }: { leagueCode: string; match: Match | undefined; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const standings = useFetch(`standings/${leagueCode}`, signal => getStandings(leagueCode, signal))
  if (standings.loading) return <Skeleton rows={8} height={26} />
  if (standings.error || !standings.data) {
    return <EmptyState icon={<BarChartIcon size={26} />} title={t.leagues.tableUnavailable} hint={t.leagues.sourceBusy} onRetry={standings.retry} />
  }

  const { groups } = standings.data
  if (groups.length === 0) return <p className="quick__text">{t.leagues.noTable}</p>
  const teamIds = match ? [match.homeTeam.id, match.awayTeam.id] : []
  const own = groups.filter(group => group.rows.some(row => teamIds.includes(row.team.id)))
  return (own.length > 0 ? own : groups).map(group => (
    <MiniTable key={group.name} group={group} leagueCode={leagueCode} title={groups.length > 1 ? group.name : undefined} teamIds={teamIds} onNavigate={onNavigate} />
  ))
}
