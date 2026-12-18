import { lazy, Suspense, useCallback, useEffect, useMemo, useState } from 'react'
import { isInPlay } from './api/types'
import { EmptyState, LogoMark, Skeleton } from './components/common'
import { ConnectionBadge } from './components/ConnectionBadge'
import { DateNav, MaxDaysAway } from './components/DateNav'
import { ErrorBoundary } from './components/ErrorBoundary'
import { HeaderTools } from './components/HeaderTools'
import { LeagueSection } from './components/LeagueSection'
import { MatchRow } from './components/MatchRow'
import { TabBar } from './components/TabBar'
import { AlertsContext, useAlertsController } from './alerts/useAlerts'
import { pinFavorites } from './favorites/pinned'
import { useFavorites } from './favorites/useFavorites'
import { useI18n } from './i18n/useI18n'
import { useLiveScores } from './live/useLiveScores'
import { useShowOdds } from './oddsPreference'
import type { Route } from './route'
import { routeFromSearch, routeToSearch, sameRoute } from './route'
import { useSlowStart } from './live/slowStart'
import { addDays, formatLongDate, istanbulToday } from './time'

// Non-home views are split into separate chunks so the initial match list loads fast.
const MatchPage = lazy(() => import('./components/MatchPage').then(m => ({ default: m.MatchPage })))
const TeamPage = lazy(() => import('./components/TeamPage').then(m => ({ default: m.TeamPage })))
const LeaguePage = lazy(() => import('./components/LeaguePages').then(m => ({ default: m.LeaguePage })))
const LeaguesPage = lazy(() => import('./components/LeaguePages').then(m => ({ default: m.LeaguesPage })))
const FavoritesPage = lazy(() => import('./favorites/FavoritesPage').then(m => ({ default: m.FavoritesPage })))

type Filter = 'all' | 'live'

/** ?date=2026-10-10 → days from today, so a shared link or a reload opens the same day. Invalid or too far: today. */
function offsetFromUrl(): number {
  const date = new URLSearchParams(window.location.search).get('date')
  if (!date || !/^\d{4}-\d{2}-\d{2}$/.test(date)) return 0
  const offset = Math.round((Date.parse(`${date}T00:00:00Z`) - Date.parse(`${istanbulToday()}T00:00:00Z`)) / 86_400_000)
  return Math.abs(offset) <= MaxDaysAway ? offset : 0
}

function writeOffsetToUrl(offset: number) {
  const url = new URL(window.location.href)
  if (offset === 0) url.searchParams.delete('date')
  else url.searchParams.set('date', addDays(istanbulToday(), offset))
  window.history.replaceState(window.history.state, '', url)
}

/** Marks history entries we pushed, so Back inside the app can tell them from the page the visitor came from. */
interface AppHistoryState {
  inApp?: boolean
}

/** The open page, in step with the URL and the browser's Back and Forward. */
function useRoute() {
  const [route, setRoute] = useState(() => routeFromSearch(window.location.search))

  useEffect(() => {
    const onPopState = () => setRoute(routeFromSearch(window.location.search))
    window.addEventListener('popstate', onPopState)
    return () => window.removeEventListener('popstate', onPopState)
  }, [])

  const navigate = useCallback((next: Route) => {
    if (sameRoute(next, routeFromSearch(window.location.search))) return
    const url = window.location.pathname + routeToSearch(next, window.location.search)
    window.history.pushState({ inApp: true } satisfies AppHistoryState, '', url)
    setRoute(next)
    window.scrollTo(0, 0)
  }, [])

  /** Back to where the visitor was. Arrived by a link, there is no such page: the matches of the day instead. */
  const back = useCallback(() => {
    if ((window.history.state as AppHistoryState | null)?.inApp) {
      window.history.back()
    } else {
      const home: Route = { view: 'matches' }
      window.history.replaceState(null, '', window.location.pathname + routeToSearch(home, window.location.search))
      setRoute(home)
    }
  }, [])

  return { route, navigate, back }
}

export default function App() {
  const [dayOffset, setDayOffsetState] = useState(offsetFromUrl)
  useEffect(() => {
    const onPopState = () => setDayOffsetState(offsetFromUrl())
    window.addEventListener('popstate', onPopState)
    return () => window.removeEventListener('popstate', onPopState)
  }, [])
  const setDayOffset = (offset: number) => {
    setDayOffsetState(offset)
    writeOffsetToUrl(offset)
  }
  const [filter, setFilter] = useState<Filter>('all')
  const { route, navigate, back } = useRoute()
  const { t, language } = useI18n()

  useEffect(() => {
    if (route.view === 'matches') {
      document.title = t.common.siteTitle
    }
  }, [route.view, t.common.siteTitle])

  const { favorites } = useFavorites()
  const favoriteCount = favorites.teams.length + favorites.leagues.length
  const favoriteTeamIds = useMemo(() => new Set(favorites.teams.map(t => t.teamId)), [favorites.teams])

  // Alerts listen to every live update; a click on one opens the match.
  const alerts = useAlertsController(favoriteTeamIds, match => navigate({ view: 'match', leagueCode: match.leagueCode, matchId: match.id }), t, language)
  const { leagues, loaded, status, date, recentGoals, error, watchMatch, retry } = useLiveScores(dayOffset, alerts.handleUpdate)

  const leagueOf = (code: string) => leagues.find(l => l.code === code)
  const routeKey = JSON.stringify(route)

  return (
    <AlertsContext.Provider value={alerts.value}>
    <div className="app">
      <a className="skip-link" href="#main-content">{t.common.skipToContent}</a>
      <div className="appbar">
      <header className="topbar">
        <div className="topbar__title">
          <h1>
            <button className="topbar__home" onClick={() => navigate({ view: 'matches' })}>
              <LogoMark />
              <span className="topbar__name">CanlıSkor</span>
            </button>
          </h1>
          <span className="topbar__date">{formatLongDate(date, t)}</span>
        </div>
        <div className="topbar__side">
          <ConnectionBadge status={status} />
          <HeaderTools />
        </div>
      </header>

      <nav className="mainnav" aria-label={t.nav.sections}>
        <button
          className={route.view === 'matches' || route.view === 'match' ? 'mainnav__item mainnav__item--active' : 'mainnav__item'}
          aria-current={route.view === 'matches' || route.view === 'match' ? 'page' : undefined}
          onClick={() => navigate({ view: 'matches' })}
        >
          {t.nav.matches}
        </button>
        <button
          className={route.view === 'leagues' || route.view === 'league' || route.view === 'team' ? 'mainnav__item mainnav__item--active' : 'mainnav__item'}
          aria-current={route.view === 'leagues' || route.view === 'league' || route.view === 'team' ? 'page' : undefined}
          onClick={() => navigate({ view: 'leagues' })}
        >
          {t.nav.leagues}
        </button>
        <button
          className={route.view === 'favorites' ? 'mainnav__item mainnav__item--active' : 'mainnav__item'}
          aria-current={route.view === 'favorites' ? 'page' : undefined}
          onClick={() => navigate({ view: 'favorites' })}
        >
          <span aria-hidden>★</span> {t.nav.favourites}{favoriteCount > 0 && <span className="mainnav__count">{favoriteCount}</span>}
        </button>
      </nav>
      </div>

      {/* Keyed by page, so each one fades in, isolates errors and starts with its own state. */}
      <div className="page-enter" key={routeKey}>
        <ErrorBoundary key={routeKey} t={t} onReset={() => navigate({ view: 'matches' })}>
        <Suspense fallback={<main id="main-content" className="page"><Skeleton rows={6} height={24} /></main>}>
        {route.view === 'match' && (
          <MatchPage
            leagueCode={route.leagueCode}
            matchId={route.matchId}
            leagueName={leagueOf(route.leagueCode)?.name}
            pushed={leagueOf(route.leagueCode)?.matches.find(m => m.id === route.matchId)}
            watchMatch={watchMatch}
            onNavigate={navigate}
            onClose={back}
          />
        )}
        {route.view === 'team' && (
          <TeamPage
            key={`${route.leagueCode}/${route.teamId}`}
            leagueCode={route.leagueCode}
            teamId={route.teamId}
            leagueName={leagueOf(route.leagueCode)?.name}
            onNavigate={navigate}
            onBack={back}
          />
        )}
        {route.view === 'league' && (
          <LeaguePage leagueCode={route.leagueCode} leagueName={leagueOf(route.leagueCode)?.name} onNavigate={navigate} onBack={back} />
        )}
        {route.view === 'leagues' && <LeaguesPage onNavigate={navigate} />}
        {route.view === 'favorites' && <FavoritesPage onNavigate={navigate} />}
        {route.view === 'matches' && (
          <MatchList
            dayOffset={dayOffset}
            onDayChange={setDayOffset}
            filter={filter}
            onFilterChange={setFilter}
            leagues={leagues}
            loaded={loaded}
            offline={status === 'offline'}
            error={error}
            onRetry={retry}
            recentGoals={recentGoals}
            onNavigate={navigate}
          />
        )}
        </Suspense>
        </ErrorBoundary>
      </div>

      <footer className="footer">
        {t.footer.line}
        <span className="footer__note">{t.footer.note}</span>
      </footer>
    </div>
    </AlertsContext.Provider>
  )
}

interface MatchListProps {
  dayOffset: number
  onDayChange: (offset: number) => void
  filter: Filter
  onFilterChange: (filter: Filter) => void
  leagues: ReturnType<typeof useLiveScores>['leagues']
  loaded: boolean
  offline: boolean
  error: string | null
  onRetry: () => void
  recentGoals: ReadonlySet<string>
  onNavigate: (route: Route) => void
}

/** The matches of one day, grouped by league. Leagues without a match that day aren't listed here. */
function MatchList({ dayOffset, onDayChange, filter, onFilterChange, leagues, loaded, offline, error, onRetry, recentGoals, onNavigate }: MatchListProps) {
  const { t } = useI18n()
  // Nothing to show yet and it is taking long: most likely the server is waking up.
  const { slowStart, restart: waitAgain } = useSlowStart(!loaded && leagues.length === 0)
  // The Live tab only means something today; other days always show everything.
  const isToday = dayOffset === 0
  const effectiveFilter: Filter = isToday ? filter : 'all'

  const liveLeagues = useMemo(
    () => leagues
      .map(l => ({ ...l, matches: l.matches.filter(m => isInPlay(m.status)) }))
      .filter(l => l.matches.length > 0),
    [leagues],
  )
  const liveCount = useMemo(() => liveLeagues.reduce((n, l) => n + l.matches.length, 0), [liveLeagues])
  // Favourite teams' matches on top, favourite leagues first.
  const { favorites } = useFavorites()
  const { showOdds, toggle: toggleOdds } = useShowOdds()
  const pinned = useMemo(
    () => pinFavorites(effectiveFilter === 'live' ? liveLeagues : leagues, favorites),
    [effectiveFilter, liveLeagues, leagues, favorites],
  )
  const shown = pinned.leagues

  const emptyTitle = effectiveFilter === 'live'
    ? t.matchList.noneLive
    : isToday ? t.matchList.noneToday : t.matchList.noneThatDay

  const filterOptions = useMemo(() => [
    { id: 'all' as const, label: t.matchList.all },
    { id: 'live' as const, label: <>{t.matchList.live} <span className="tab__count">{liveCount}</span></> },
  ], [t.matchList.all, t.matchList.live, liveCount])

  return (
    <>
      <DateNav offset={dayOffset} onChange={onDayChange} />

      <div className="listbar">
        {isToday && (
          <TabBar
            ariaLabel={t.matchList.filter}
            options={filterOptions}
            active={filter}
            onChange={onFilterChange}
          />
        )}
        <button className="odds-toggle" role="switch" aria-checked={showOdds} title={t.odds.toggleTitle} onClick={toggleOdds}>
          {t.odds.toggle}
          <span className="odds-toggle__track" aria-hidden><span className="odds-toggle__knob" /></span>
        </button>
      </div>

      {/* While another day loads, the previous one stays visible but dimmed. */}
      <main id="main-content" className={loaded ? undefined : 'is-loading'} aria-busy={!loaded}>
        {slowStart === 'waking' && <p className="notice notice--waking" role="status">{t.matchList.waking}</p>}
        {slowStart === 'timedOut' && (
          <p className="notice notice--error" role="alert">
            {t.matchList.noAnswer}{' '}
            <button className="notice__retry" onClick={() => { waitAgain(); onRetry() }}>{t.common.tryAgain}</button>
          </p>
        )}
        {slowStart === 'no' && error && offline && <p className="notice notice--error" role="alert">{t.matchList.cantReach(error)}</p>}
        {!loaded && leagues.length === 0 ? (
          <MatchListSkeleton />
        ) : shown.length === 0 ? (
          <div className="panel">
            <EmptyState
              icon="📅"
              title={emptyTitle}
              hint={effectiveFilter === 'live' ? t.matchList.hintLive : t.matchList.hintOther}
            />
          </div>
        ) : (
          <>
            {pinned.teamMatches.length > 0 && (
              <section className="league league--pinned" aria-label={t.matchList.yourTeams}>
                <header className="league__header">
                  <h2><span aria-hidden>★</span> {t.matchList.yourTeams}</h2>
                </header>
                <ul className="league__matches">
                  {pinned.teamMatches.map(match => (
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
            )}
            {shown.map(league => (
              <LeagueSection key={league.code} league={league} recentGoals={recentGoals} showOdds={showOdds} onNavigate={onNavigate} />
            ))}
          </>
        )}
      </main>
    </>
  )
}

function MatchListSkeleton() {
  const { t } = useI18n()

  return (
    <div aria-label={t.matchList.loading}>
      {[5, 3].map(rows => (
        <section key={rows} className="league league--skeleton">
          <Skeleton rows={rows} height={22} />
        </section>
      ))}
    </div>
  )
}
