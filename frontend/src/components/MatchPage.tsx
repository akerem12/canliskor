import { useEffect, useId, useState } from 'react'
import { MatchAlertButton } from '../alerts/AlertControls'
import { getCompetitions, getExpectedLineups, getSquad, getStandings } from '../api/http'
import type { Match, MatchEvent } from '../api/types'
import { prefetch, useFetch } from '../api/useFetch'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import { lazyPage } from '../lazyPage'
import type { WatchMatch } from '../live/useLiveScores'
import { useMatchDetail } from '../live/useMatchDetail'
import type { Scorer } from '../matchEvents'
import { scorersBySide, shortPlayerName } from '../matchEvents'
import { PlayerName } from '../players/PlayerName'
import type { Route } from '../route'
import { useSpoilers } from '../spoilers'
import { formatTime } from '../time'
import { tabFromUrl, writeTabToUrl } from '../urlTab'
import { EmptyState, Skeleton } from './common'
import { AlertTriangleIcon, BallIcon, BarChartIcon, EyeIcon } from './Icons'
import { Lineups } from './Lineups'
import { LiveStandings } from './LiveStandings'
import { MatchActions } from './MatchActions'
import { Events } from './MatchEvents'
import { MatchHero } from './MatchHero'
import { MatchOverview } from './MatchOverview'
import { Momentum } from './Momentum'
import { Stats } from './MatchStats'
import { Squads } from './Squads'
import { TabBar } from './TabBar'

interface Props {
  leagueCode: string
  matchId: string
  leagueName: string | undefined
  /** The match as kept current over SignalR (live clock, score), if it is on the day being shown. */
  pushed: Match | undefined
  watchMatch: WatchMatch
  onNavigate: (route: Route) => void
  onClose: () => void
}

/** Only fetched when the statistics are opened. */
const analysis = () => import('./matchAnalysisCards')
const MatchCharts = lazyPage(() => analysis().then(file => file.MatchCharts), message => message)
const SeasonComparison = lazyPage(() => analysis().then(file => file.SeasonComparison), message => message)

const tabs = ['details', 'lineups', 'stats', 'standings', 'squads'] as const
type Tab = typeof tabs[number]

// Support older shared links containing &tab=events by mapping them into the combined details tab.
const urlTabs = [...tabs, 'events'] as const
function matchTabFromUrl(): Tab | null {
  const raw = tabFromUrl(urlTabs)
  return raw === 'events' ? 'details' : raw
}

const tabLabel = (tab: Tab, t: Dictionary) => ({
  details: t.match.overview,
  lineups: t.match.lineups,
  stats: t.match.statistics,
  standings: t.match.standings,
  squads: t.match.squads,
})[tab]

/** One match on a page of its own: the scoreline, then its details & events, line-ups, statistics, table and squads as tabs. */
export function MatchPage({ leagueCode, matchId, leagueName, pushed, watchMatch, onNavigate, onClose }: Props) {
  const { t } = useI18n()
  const tabIdPrefix = useId()
  const { detail, error, retry } = useMatchDetail(leagueCode, matchId, pushed, watchMatch)
  // The day's list only knows the leagues that play on that day.
  const competitions = useFetch('competitions', getCompetitions)
  const league = leagueName ?? competitions.data?.find(({ code }) => code === leagueCode)?.name ?? leagueCode
  const [pickedTab, setPickedTab] = useState<Tab>(() => matchTabFromUrl() ?? 'details')
  // Keep opened tabs mounted so switching back doesn't re-fetch standings, squads or possible line-ups.
  const [opened, setOpened] = useState<ReadonlySet<Tab>>(() => new Set([pickedTab]))

  const pickTab = (picked: Tab) => {
    setPickedTab(picked)
    setOpened(previous => new Set(previous).add(picked))
    writeTabToUrl(picked)
  }

  // Honor deep-links (e.g. tapping a line-ups notification while this match is already open).
  useEffect(() => {
    const onPopState = () => {
      const fromUrl = matchTabFromUrl()
      if (fromUrl) {
        setPickedTab(fromUrl)
        setOpened(previous => new Set(previous).add(fromUrl))
      }
    }
    window.addEventListener('popstate', onPopState)
    return () => window.removeEventListener('popstate', onPopState)
  }, [])

  // The pushed match has the live clock; the detail's copy may be up to one refresh behind.
  const match = pushed ?? detail?.match
  const tab = pickedTab
  const spoilers = useSpoilers()
  // Everything below the head of the page tells how the match went, so all of it waits.
  const isHidden = match !== undefined && spoilers.isHidden(match)

  useEffect(() => {
    if (!match) return
    const score = match.score && !isHidden ? `${match.score.home}-${match.score.away}` : 'vs'
    document.title = `${match.homeTeam.shortName} ${score} ${match.awayTeam.shortName} · CanlıSkor`
  }, [match, isHidden])

  // Prefetch possible line-ups in the background for scheduled matches so the tab opens instantly.
  useEffect(() => {
    if (!detail || detail.lineups || match?.status !== 'Scheduled') return
    prefetch(`expected-lineups/${match.leagueCode}/${match.id}`, () => getExpectedLineups(match.leagueCode, match.id))
  }, [detail, match?.id, match?.leagueCode, match?.status])

  const prefetchTab = (tabId: Tab) => {
    if (!match) return
    if (tabId === 'squads') {
      prefetch(`squad/${match.leagueCode}/${match.homeTeam.id}`, () => getSquad(match.leagueCode, match.homeTeam.id))
      prefetch(`squad/${match.leagueCode}/${match.awayTeam.id}`, () => getSquad(match.leagueCode, match.awayTeam.id))
    } else if (tabId === 'standings') {
      prefetch(`standings/${match.leagueCode}`, () => getStandings(match.leagueCode))
    } else if (tabId === 'lineups' && !detail?.lineups && match.status === 'Scheduled') {
      prefetch(`expected-lineups/${match.leagueCode}/${match.id}`, () => getExpectedLineups(match.leagueCode, match.id))
    }
  }

  const tabOptions = tabs.map(known => ({ id: known, label: tabLabel(known, t) }))

  return (
    <main id="main-content" className="detail" aria-label={match ? t.match.versus(match.homeTeam.name, match.awayTeam.name) : t.match.details}>
      {match ? (
        <MatchHero
          match={match}
          leagueName={league}
          venue={detail?.info?.venue ?? match.venue}
          before={<button className="page__back" onClick={onClose}>{t.common.back}</button>}
          actions={<MatchAlertButton match={match} />}
          onOpenLeague={() => onNavigate({ view: 'league', leagueCode })}
          onOpenTeam={teamId => onNavigate({ view: 'team', leagueCode, teamId })}
        >
          {detail && !isHidden && <Scorers events={detail.events} leagueCode={match.leagueCode} />}
          <MatchActions match={match} leagueName={league} events={detail?.events ?? []} isHidden={isHidden} />
        </MatchHero>
      ) : (
        <header className="detail__top"><button className="page__back" onClick={onClose}>{t.common.back}</button></header>
      )}
      <div className="detail__body">
      {!match && !error && <Skeleton rows={4} height={22} />}
      {match && !detail && !error && !isHidden && <Skeleton rows={6} />}
      {error && !detail && <EmptyState icon={<AlertTriangleIcon size={28} />} title={t.match.cantLoad} hint={t.match.cantLoadHint} onRetry={retry} />}

      {isHidden && (
        <EmptyState icon={<EyeIcon size={28} />} title={t.spoilers.title} hint={t.spoilers.hint} />
      )}
      {detail && match && !isHidden && (
        <>
          <TabBar
            ariaLabel={t.match.sections}
            options={tabOptions}
            active={tab}
            onChange={pickTab}
            onHover={prefetchTab}
            idPrefix={tabIdPrefix}
          />

          {opened.has('details') && (
            <div role="tabpanel" id={`${tabIdPrefix}-panel-details`} aria-labelledby={`${tabIdPrefix}-tab-details`} hidden={tab !== 'details'}>
              <MatchOverview
                detail={detail}
                match={match}
                events={<Events events={detail.events} match={match} />}
                eventsFirst={match.status !== 'Scheduled' || detail.events.some(e => e.type !== 'PenaltyAwarded' && e.type !== 'PenaltyCancelled')}
              />
            </div>
          )}
          {opened.has('lineups') && (
            <div role="tabpanel" id={`${tabIdPrefix}-panel-lineups`} aria-labelledby={`${tabIdPrefix}-tab-lineups`} hidden={tab !== 'lineups'}>
              <Lineups lineups={detail.lineups} match={match} ratings={detail.ratings ?? null} noRatings={detail.noRatings} />
            </div>
          )}
          {opened.has('stats') && (
            <div role="tabpanel" id={`${tabIdPrefix}-panel-stats`} aria-labelledby={`${tabIdPrefix}-tab-stats`} hidden={tab !== 'stats'}>
              <div className="overview">
                <Momentum match={match} detail={detail} />
                {match.status !== 'Scheduled' && (
                  <Stats stats={detail.stats}><MatchCharts match={match} detail={detail} /></Stats>
                )}
                <SeasonComparison match={match} fallback={detail.stats.length === 0 ? <p className="detail__empty">{t.match.statsLater}</p> : null} />
              </div>
            </div>
          )}
          {opened.has('standings') && (
            <div role="tabpanel" id={`${tabIdPrefix}-panel-standings`} aria-labelledby={`${tabIdPrefix}-tab-standings`} hidden={tab !== 'standings'}>
              <MatchStandings match={match} onNavigate={onNavigate} />
            </div>
          )}
          {opened.has('squads') && (
            <div role="tabpanel" id={`${tabIdPrefix}-panel-squads`} aria-labelledby={`${tabIdPrefix}-tab-squads`} hidden={tab !== 'squads'}>
              <Squads match={match} />
            </div>
          )}
          {tab !== 'squads' && tab !== 'standings' && <p className="detail__updated">{t.common.updated(formatTime(detail.lastUpdatedUtc))}</p>}
        </>
      )}
      </div>
    </main>
  )
}

/** The competition's table, the two teams' rows marked; in a group stage, only their groups. */
function MatchStandings({ match, onNavigate }: { match: Match; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const standings = useFetch(`standings/${match.leagueCode}`, signal => getStandings(match.leagueCode, signal))

  return (
    <section aria-label={t.match.standings}>
      {standings.loading && <Skeleton rows={12} />}
      {standings.error && <EmptyState icon={<BarChartIcon size={28} />} title={t.leagues.tableUnavailable} hint={t.leagues.sourceBusy} onRetry={standings.retry} />}
      {standings.data && (standings.data.groups.length === 0
        ? <EmptyState icon={<BarChartIcon size={28} />} title={t.leagues.noTable} hint={t.leagues.noTableHintTeam} />
        : (
          <LiveStandings
            standings={standings.data}
            teamIds={[match.homeTeam.id, match.awayTeam.id]}
            changed={`${match.status}|${match.score?.home}-${match.score?.away}`}
            onSettled={standings.retry}
            onNavigate={onNavigate}
          />
        ))}
    </section>
  )
}

/** Who scored and when, under each team's crest, so nobody has to open Events for it. Nothing at all without goals. */
function Scorers({ events, leagueCode }: { events: MatchEvent[]; leagueCode: string }) {
  const { t } = useI18n()
  const { home, away } = scorersBySide(events)
  if (home.length === 0 && away.length === 0) return null

  return (
    <section className="scorers" aria-label={t.match.scorers}>
      <ul className="scorers__side scorers__side--home">
        {home.map((scorer, i) => <ScorerLine key={scorer.playerId ?? `${scorer.name ?? 'unknown'}-${i}`} scorer={scorer} leagueCode={leagueCode} />)}
      </ul>
      <span className="scorers__ball" aria-hidden><BallIcon size={13} /></span>
      <ul className="scorers__side scorers__side--away">
        {away.map((scorer, i) => <ScorerLine key={scorer.playerId ?? `${scorer.name ?? 'unknown'}-${i}`} scorer={scorer} leagueCode={leagueCode} />)}
      </ul>
    </section>
  )
}

function ScorerLine({ scorer, leagueCode }: { scorer: Scorer; leagueCode: string }) {
  const { t } = useI18n()
  const name = scorer.name ?? t.match.unknownPlayer

  return (
    <li className="scorers__line">
      <span className="scorers__name">
        <PlayerName leagueCode={leagueCode} playerId={scorer.playerId} name={name} label={shortPlayerName(name)} />
      </span>
      <span className="scorers__minutes">
        {scorer.goals.map((goal, i) => (
          <span key={i} className="scorers__goal">
            {goal.clock}
            {goal.type === 'PenaltyGoal' && <span title={t.match.penaltyTitle}> {t.match.penaltyShort}</span>}
            {goal.type === 'OwnGoal' && <span className="scorers__own-goal" title={t.lineups.ownGoal}> {t.match.ownGoal}</span>}
            {i < scorer.goals.length - 1 && ', '}
          </span>
        ))}
      </span>
    </li>
  )
}
