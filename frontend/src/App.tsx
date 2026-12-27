import { useCallback, useEffect, useMemo, useState } from 'react'
import { AccountButton } from './account/AccountButton'
import { AccountProblem } from './account/AccountProblem'
import { getCompetitions } from './api/http'
import type { DayCompleteness } from './api/types'
import { isInPlay } from './api/types'
import { useFetch } from './api/useFetch'
import { EmptyState, LogoMark, Skeleton } from './components/common'
import { ConnectionBadge } from './components/ConnectionBadge'
import { DateNav, MaxDaysAway } from './components/DateNav'
import { ErrorBoundary } from './components/ErrorBoundary'
import { HeaderTools } from './components/HeaderTools'
import { ActivityIcon, CalendarIcon, FlagIcon, LayoutGridIcon, StarIcon } from './components/Icons'
import { LeagueSection } from './components/LeagueSection'
import { LeftSidebar } from './components/LeftSidebar'
import { LiveSpotlight } from './components/LiveSpotlight'
import { MatchRow } from './components/MatchRow'
import { RightRail } from './components/RightRail'
import { TabBar } from './components/TabBar'
import { TeamSearchBox } from './components/TeamSearchBox'
import { AlertsContext, useAlertsController } from './alerts/useAlerts'
import { pinFavorites } from './favorites/pinned'
import { useFavorites } from './favorites/useFavorites'
import { useI18n } from './i18n/useI18n'
import { useLiveScores } from './live/useLiveScores'
import { useShowOdds } from './oddsPreference'
import { AccountPage, F1DriverPage, F1Page, F1RacePage, F1TeamPage, FavoritesPage, LeaguePage, LeaguesPage, MatchPage, preloadFootball, PrivacyPage, TeamPage } from './pages'
import type { Route } from './route'
import { routeFromSearch, routeToSearch, sameRoute } from './route'
import { useSlowStart } from './live/slowStart'
import { addDays, formatLongDate, istanbulToday } from './time'

type Filter = 'all' | 'live'

const PreloadAfterMs = 1_500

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
  const { leagues, loaded, completeness, missingLeagues, status, date, recentGoals, error, watchMatch, retry } =
    useLiveScores(dayOffset, alerts.handleUpdate, alerts.needsOpenPage)

  // The scores are what everybody came for. Only once they are there may other pages take up the network.
  useEffect(() => {
    if (!loaded) return
    const timer = setTimeout(preloadFootball, PreloadAfterMs)
    return () => clearTimeout(timer)
  }, [loaded])

  const leagueOf = (code: string) => leagues.find(l => l.code === code)
  const routeKey = JSON.stringify(route)
  const totalLiveCount = useMemo(
    () => leagues.reduce((sum, league) => sum + league.matches.filter(m => isInPlay(m.status)).length, 0),
    [leagues],
  )
  const matchesNavActive = route.view === 'matches' || route.view === 'match'
  const leaguesNavActive = route.view === 'leagues' || route.view === 'league' || route.view === 'team'
  const f1NavActive = route.view === 'f1' || route.view.startsWith('f1-')
  const favNavActive = route.view === 'favorites'

  const handleSelectLive = () => {
    setDayOffset(0)
    setFilter('live')
    navigate({ view: 'matches' })
  }

  return (
    <AlertsContext.Provider value={alerts.value}>
    <div className="app">
      <a className="skip-link" href="#main-content">{t.common.skipToContent}</a>
      <header className="appbar">
        <div className="appbar__inner">
          <div className="appbar__left">
            <h1 className="topbar__heading">
              <button className="topbar__home" onClick={() => navigate({ view: 'matches' })}>
                <LogoMark />
                <span className="topbar__name">CanlıSkor</span>
              </button>
            </h1>
            <nav className="mainnav" aria-label={t.nav.sections}>
              <button
                className={matchesNavActive ? 'mainnav__item mainnav__item--active' : 'mainnav__item'}
                aria-current={matchesNavActive ? 'page' : undefined}
                onClick={() => navigate({ view: 'matches' })}
              >
                {t.nav.matches}
              </button>
              <button
                className={leaguesNavActive ? 'mainnav__item mainnav__item--active' : 'mainnav__item'}
                aria-current={leaguesNavActive ? 'page' : undefined}
                onClick={() => navigate({ view: 'leagues' })}
              >
                {t.nav.leagues}
              </button>
              <button
                className={f1NavActive ? 'mainnav__item mainnav__item--active' : 'mainnav__item'}
                aria-current={f1NavActive ? 'page' : undefined}
                onClick={() => navigate({ view: 'f1' })}
              >
                {t.nav.f1}
              </button>
              <button
                className={favNavActive ? 'mainnav__item mainnav__item--active' : 'mainnav__item'}
                aria-current={favNavActive ? 'page' : undefined}
                onClick={() => navigate({ view: 'favorites' })}
              >
                <StarIcon filled={favNavActive} size={14} className="mainnav__star" />
                {t.nav.favourites}
                {favoriteCount > 0 && <span className="mainnav__count">{favoriteCount}</span>}
              </button>
            </nav>
          </div>

          <div className="appbar__search">
            <TeamSearchBox compact onNavigate={navigate} />
          </div>

          <div className="topbar__side">
            <span className="topbar__date">{formatLongDate(date, t)}</span>
            <ConnectionBadge status={status} />
            <HeaderTools />
            <AccountButton active={route.view === 'account'} onNavigate={navigate} />
          </div>
        </div>
      </header>

      <div className="shell">
        <aside className="sidebar" aria-label={t.sidebar.competitions}>
          <LeftSidebar
            leagues={leagues}
            route={route}
            liveCount={totalLiveCount}
            onSelectLive={handleSelectLive}
            onNavigate={navigate}
          />
        </aside>

        {/* Keyed by page, so each one fades in, isolates errors and starts with its own state. */}
        <div className="main-col page-enter" key={routeKey}>
          <ErrorBoundary key={routeKey} t={t} onReset={() => navigate({ view: 'matches' })}>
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
          {route.view === 'f1' && <F1Page season={route.season} onNavigate={navigate} />}
          {route.view === 'f1-race' && (
            <F1RacePage season={route.season} round={route.round} onNavigate={navigate} onBack={back} />
          )}
          {route.view === 'f1-driver' && <F1DriverPage id={route.id} onBack={back} />}
          {route.view === 'f1-team' && <F1TeamPage id={route.id} onBack={back} />}
          {route.view === 'favorites' && <FavoritesPage onNavigate={navigate} />}
          {route.view === 'account' && <AccountPage page={route.page} onNavigate={navigate} onBack={back} />}
          {route.view === 'privacy' && <PrivacyPage onBack={back} />}
          {route.view === 'matches' && (
            <MatchList
              dayOffset={dayOffset}
              onDayChange={setDayOffset}
              filter={filter}
              onFilterChange={setFilter}
              leagues={leagues}
              loaded={loaded}
              completeness={completeness}
              missingLeagues={missingLeagues}
              offline={status === 'offline'}
              error={error}
              onRetry={retry}
              recentGoals={recentGoals}
              onNavigate={navigate}
            />
          )}
          </ErrorBoundary>

          <footer className="footer">
            {t.footer.line}
            <span className="footer__note">{t.footer.note}</span>
            <button className="footer__link" onClick={() => navigate({ view: 'privacy' })}>{t.footer.privacy}</button>
          </footer>
        </div>

        <aside className="aside-col" aria-label={t.rightRail.liveAndNext}>
          <RightRail leagues={leagues} isReady={loaded && completeness !== 'Loading'} route={route} onNavigate={navigate} />
        </aside>
      </div>

      <nav className="bottomnav" aria-label={t.nav.sections}>
        <button
          className={matchesNavActive ? 'bottomnav__item bottomnav__item--active' : 'bottomnav__item'}
          aria-current={matchesNavActive ? 'page' : undefined}
          onClick={() => navigate({ view: 'matches' })}
        >
          <ActivityIcon size={20} />
          <span>{t.nav.matches}</span>
        </button>
        <button
          className={leaguesNavActive ? 'bottomnav__item bottomnav__item--active' : 'bottomnav__item'}
          aria-current={leaguesNavActive ? 'page' : undefined}
          onClick={() => navigate({ view: 'leagues' })}
        >
          <LayoutGridIcon size={20} />
          <span>{t.nav.leagues}</span>
        </button>
        <button
          className={f1NavActive ? 'bottomnav__item bottomnav__item--active' : 'bottomnav__item'}
          aria-current={f1NavActive ? 'page' : undefined}
          onClick={() => navigate({ view: 'f1' })}
        >
          <FlagIcon size={20} />
          <span>{t.nav.f1}</span>
        </button>
        <button
          className={favNavActive ? 'bottomnav__item bottomnav__item--active' : 'bottomnav__item'}
          aria-current={favNavActive ? 'page' : undefined}
          onClick={() => navigate({ view: 'favorites' })}
        >
          <span className="bottomnav__icon-wrap">
            <StarIcon filled={favNavActive} size={20} />
            {favoriteCount > 0 && <span className="bottomnav__badge">{favoriteCount}</span>}
          </span>
          <span>{t.nav.favourites}</span>
        </button>
      </nav>
      <AccountProblem />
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
  completeness: DayCompleteness
  missingLeagues: string[]
  offline: boolean
  error: string | null
  onRetry: () => void
  recentGoals: ReadonlySet<string>
  onNavigate: (route: Route) => void
}

/** The matches of one day, grouped by league. Leagues without a match that day aren't listed here. */
function MatchList({
  dayOffset, onDayChange, filter, onFilterChange, leagues, loaded, completeness, missingLeagues, offline, error, onRetry, recentGoals, onNavigate,
}: MatchListProps) {
  const { t } = useI18n()
  // A server that has just started may answer before it has any matches itself: that isn't a day without matches yet.
  const isWaiting = leagues.length === 0 && (!loaded || completeness === 'Loading')
  // It is taking long: most likely the server is waking up.
  const { slowStart, restart: waitAgain } = useSlowStart(isWaiting)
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
      {isToday && liveCount > 0 && (
        <LiveSpotlight leagues={liveLeagues} recentGoals={recentGoals} onNavigate={onNavigate} />
      )}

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
        {slowStart === 'no' && error && (offline || !loaded) && <p className="notice notice--error" role="alert">{t.matchList.cantReach(error)}</p>}
        {isWaiting ? (
          <MatchListSkeleton />
        ) : shown.length === 0 ? (completeness === 'Complete' || leagues.length > 0) && (
          <div className="panel">
            <EmptyState
              icon={<CalendarIcon size={28} />}
              title={emptyTitle}
              hint={effectiveFilter === 'live' ? t.matchList.hintLive : t.matchList.hintOther}
            />
          </div>
        ) : (
          <>
            {pinned.teamMatches.length > 0 && (
              <section className="league league--pinned" aria-label={t.matchList.yourTeams}>
                <header className="league__header">
                  <h2><StarIcon filled size={14} className="league__star" /> {t.matchList.yourTeams}</h2>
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
        {loaded && !isWaiting && completeness === 'Loading' && <p className="notice notice--more" role="status">{t.matchList.moreComing}</p>}
        {loaded && completeness === 'Partial' && <MissingLeagues codes={missingLeagues} />}
      </main>
    </>
  )
}

/** Says whose matches aren't in the list, so nobody takes a gap for a day off. */
function MissingLeagues({ codes }: { codes: string[] }) {
  const { t } = useI18n()
  const { data } = useFetch('competitions', getCompetitions)
  const names = codes.map(code => data?.find(competition => competition.code === code)?.name ?? code)
  return <p className="notice notice--more" role="status">{t.matchList.missing(names.join(', '))}</p>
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
