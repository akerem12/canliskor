import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { AccountButton } from './account/AccountButton'
import { AccountProblem } from './account/AccountProblem'
import { AlertsContext, useAlertsController } from './alerts/useAlerts'
import { getCompetitions } from './api/http'
import type { DayCompleteness, LeagueMatches, Match } from './api/types'
import { useFetch } from './api/useFetch'
import { EmptyState, LogoMark, Skeleton } from './components/common'
import { ConnectionNotice } from './components/ConnectionBadge'
import { DateNav, MaxDaysAway } from './components/DateNav'
import { ErrorBoundary } from './components/ErrorBoundary'
import { AlertTriangleIcon, BallIcon, CalendarIcon, FlagIcon, PinIcon, SearchIcon, StarIcon, TrophyIcon, UserIcon } from './components/Icons'
import { LeagueSection } from './components/LeagueSection'
import { LeftSidebar } from './components/LeftSidebar'
import { MatchRow } from './components/MatchRow'
import { Notice } from './components/Notice'
import { RightRail } from './components/RightRail'
import { SearchBox } from './components/SearchBox'
import { SearchSheet } from './components/SearchSheet'
import { SettingsMenu, ThemeButton } from './components/SettingsMenu'
import { DataSaverContext, useDataSaver } from './dataSaver'
import { personalMatches, pinFavorites } from './favorites/pinned'
import { useFavorites } from './favorites/useFavorites'
import { usePlayerDetails } from './favorites/usePlayerDetails'
import { useI18n } from './i18n/useI18n'
import { isStale } from './live/liveSession'
import { useSlowStart } from './live/slowStart'
import { useLiveScores } from './live/useLiveScores'
import type { MatchFilter } from './matchFilter'
import { countLive, filterLeagues, matchFilters } from './matchFilter'
import { useShowOdds } from './oddsPreference'
import { AccountPage, F1DriverPage, F1Page, F1RacePage, F1TeamPage, FavoritesPage, LeaguePage, LeaguesPage, MatchPage, preloadFootball, PrivacyPage, TeamPage } from './pages'
import { usePins } from './pins'
import { PlayerProfileProvider } from './players/PlayerProfileProvider'
import type { Route } from './route'
import { routeFromSearch, routeToSearch, sameRoute } from './route'
import { SpoilersContext, useSpoilers, useSpoilersController } from './spoilers'
import { addDays, formatTime, istanbulToday } from './time'
import { PanelWidth, SidebarWidth, useMediaQuery } from './useMediaQuery'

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

/** What a history entry keeps besides its address. */
interface AppHistoryState {
  /** Pushed by this page, so Back inside the site can be told from the page the visitor came from. */
  inApp?: boolean
  /** Where the page was scrolled to when it was left. */
  scroll?: number
}

const historyState = () => (window.history.state ?? {}) as AppHistoryState

/** The open page, in step with the URL and the browser's Back and Forward. */
function useRoute() {
  const [route, setRoute] = useState<Route>(() => routeFromSearch(window.location.search))
  const returnTo = useRef<number | null>(null)

  useEffect(() => {
    const onPopState = () => {
      returnTo.current = historyState().scroll ?? null
      setRoute(routeFromSearch(window.location.search))
    }
    window.addEventListener('popstate', onPopState)
    return () => window.removeEventListener('popstate', onPopState)
  }, [])

  // Back in the list, as soon as it is as long again as it was.
  useLayoutEffect(() => {
    if (returnTo.current !== null) window.scrollTo({ top: returnTo.current, behavior: 'instant' })
    returnTo.current = null
  }, [route])

  const navigate = useCallback((next: Route) => {
    if (sameRoute(next, routeFromSearch(window.location.search))) return
    const url = window.location.pathname + routeToSearch(next, window.location.search)
    window.history.replaceState({ ...historyState(), scroll: window.scrollY } satisfies AppHistoryState, '')
    window.history.pushState({ inApp: true } satisfies AppHistoryState, '', url)
    setRoute(next)
    window.scrollTo(0, 0)
  }, [])

  /** Back to where the visitor was. Arrived by a link, there is no such page: the matches of the day instead. */
  const back = useCallback(() => {
    if (historyState().inApp) {
      window.history.back()
    } else {
      const home: Route = { view: 'matches' }
      window.history.replaceState(null, '', window.location.pathname + routeToSearch(home, window.location.search))
      setRoute(home)
    }
  }, [])

  return { route, navigate, back }
}

/** A key pressed while typing belongs to the field. */
const isTyping = (target: EventTarget | null) =>
  target instanceof HTMLElement && (target.isContentEditable || target.closest('input, textarea, select') !== null)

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
  // Kept here rather than in the list, so that coming back from another page finds the list as it was.
  const [filter, setFilter] = useState<MatchFilter>('all')
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(new Set())
  const toggleLeague = useCallback((code: string) => setCollapsed(current => {
    const next = new Set(current)
    if (!next.delete(code)) next.add(code)
    return next
  }), [])
  const { route, navigate, back } = useRoute()
  const { t, language } = useI18n()
  const hasPanel = useMediaQuery(PanelWidth)
  const hasSidebar = useMediaQuery(SidebarWidth)

  useEffect(() => {
    if (route.view === 'matches') {
      document.title = t.common.siteTitle
    }
  }, [route.view, t.common.siteTitle])

  const { favorites } = useFavorites()
  const favoriteTeamIds = useMemo(() => new Set(favorites.teams.map(t => t.teamId)), [favorites.teams])

  // Alerts listen to every live update; a click on one opens the match.
  const openMatch = useCallback((match: Match) => navigate({ view: 'match', leagueCode: match.leagueCode, matchId: match.id }), [navigate])
  const alerts = useAlertsController(favoriteTeamIds, favorites.players, openMatch, t, language)
  const { leagues, loaded, completeness, missingLeagues, status, recentGoals, error, watchMatch, retry } =
    useLiveScores(dayOffset, alerts.handleUpdate, alerts.needsOpenPage)

  const { isOn: isSavingData } = useDataSaver()
  const spoilers = useSpoilersController()

  // The scores are what everybody came for. Only once they are there may other pages take up the network, and none
  // before it is opened where data is saved.
  useEffect(() => {
    if (!loaded || isSavingData) return
    const timer = setTimeout(preloadFootball, PreloadAfterMs)
    return () => clearTimeout(timer)
  }, [loaded, isSavingData])

  const leagueOf = (code: string) => leagues.find(l => l.code === code)
  const routeKey = JSON.stringify(route)
  const besideList = route.view === 'matches'

  const [isSearchOpen, setIsSearchOpen] = useState(false)
  const openSearch = useCallback(() => {
    // The field in the header, or without one the window that has it.
    const field = document.querySelector<HTMLInputElement>('.appbar [data-search]')
    if (field) field.focus()
    else setIsSearchOpen(true)
  }, [])
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key !== '/' || event.ctrlKey || event.metaKey || event.altKey || isTyping(event.target) || document.querySelector('dialog[open]')) return
      event.preventDefault()
      openSearch()
    }
    document.addEventListener('keydown', onKeyDown)
    return () => document.removeEventListener('keydown', onKeyDown)
  }, [openSearch])

  const sections = [
    { view: 'matches', label: t.nav.matches, Icon: BallIcon, isActive: besideList || route.view === 'match' },
    { view: 'leagues', label: t.nav.leagues, Icon: TrophyIcon, isActive: route.view === 'leagues' || route.view === 'league' || route.view === 'team' },
    { view: 'favorites', label: t.nav.favourites, Icon: StarIcon, isActive: route.view === 'favorites' },
    { view: 'f1', label: t.nav.f1, Icon: FlagIcon, isActive: route.view === 'f1' || route.view.startsWith('f1-') },
  ] as const
  const menu = (className: 'mainnav' | 'bottomnav') => (
    <nav className={className} aria-label={t.nav.sections}>
      {sections.map(({ view, label, Icon, isActive }) => (
        <button
          key={view}
          className={isActive ? `${className}__item ${className}__item--active` : `${className}__item`}
          aria-current={isActive ? 'page' : undefined}
          onClick={() => navigate({ view })}
        >
          <Icon size={20} />
          <span>{label}</span>
        </button>
      ))}
    </nav>
  )

  return (
    <AlertsContext.Provider value={alerts.value}>
    <SpoilersContext.Provider value={spoilers}>
    <DataSaverContext.Provider value={isSavingData}>
    {/* Inside the alerts: a player's profile has the bell for them. */}
    <PlayerProfileProvider>
    <div className={isStale(status) ? 'app app--stale' : 'app'}>
      <a className="skip-link" href="#main-content">{t.common.skipToContent}</a>
      <header className="appbar">
        <div className="appbar__inner frame">
          <h1 className="topbar__heading">
            <button className="topbar__home" onClick={() => navigate({ view: 'matches' })}>
              <LogoMark />
              <span className="topbar__name">Canlı<span>Skor</span></span>
            </button>
          </h1>
          {menu('mainnav')}
          <div className="topbar__side">
            {hasPanel
              ? <div className="appbar__search"><SearchBox variant="header" onNavigate={navigate} /></div>
              : <button className="iconbutton" aria-label={t.search.open} title={t.search.open} onClick={openSearch}><SearchIcon size={20} /></button>}
            <SettingsMenu status={status} onNavigate={navigate} />
            <ThemeButton />
            <AccountButton active={route.view === 'account'} onNavigate={navigate} />
          </div>
        </div>
        <ConnectionNotice status={status} asOf={latestUpdate(leagues)} />
      </header>

      <div className="shell frame">
        {hasSidebar && (
          <aside className="sidebar" aria-label={t.sidebar.leagues}>
            <LeftSidebar leagues={leagues} route={route} onSearch={openSearch} onNavigate={navigate} />
          </aside>
        )}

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
          {route.view === 'favorites' && <FavoritesPage onNavigate={navigate} onSearch={openSearch} />}
          {route.view === 'account' && <AccountPage page={route.page} onNavigate={navigate} onBack={back} />}
          {route.view === 'privacy' && <PrivacyPage onBack={back} />}
          {besideList && (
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
              collapsed={collapsed}
              onToggleLeague={toggleLeague}
              onOpen={openMatch}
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

        {hasPanel && (
          <aside className="aside-col" aria-label={t.rightRail.upcoming}>
            <RightRail
              leagues={leagues}
              isReady={loaded && completeness !== 'Loading'}
              route={route}
              onOpen={openMatch}
              onNavigate={navigate}
            />
          </aside>
        )}
      </div>

      {menu('bottomnav')}
      {isSearchOpen && <SearchSheet onNavigate={navigate} onClose={() => setIsSearchOpen(false)} />}
      <div className="toasts">
        <Notice />
        <AccountProblem />
      </div>
    </div>
    </PlayerProfileProvider>
    </DataSaverContext.Provider>
    </SpoilersContext.Provider>
    </AlertsContext.Provider>
  )
}

/** When any of these scores last came from the data source; null without scores. */
const latestUpdate = (leagues: LeagueMatches[]): string | null =>
  leagues.reduce<string | null>((latest, { lastUpdatedUtc }) => (latest !== null && Date.parse(latest) >= Date.parse(lastUpdatedUtc) ? latest : lastUpdatedUtc), null)

interface MatchListProps {
  dayOffset: number
  onDayChange: (offset: number) => void
  filter: MatchFilter
  onFilterChange: (filter: MatchFilter) => void
  leagues: LeagueMatches[]
  loaded: boolean
  completeness: DayCompleteness
  missingLeagues: string[]
  offline: boolean
  error: string | null
  onRetry: () => void
  recentGoals: ReadonlySet<string>
  collapsed: ReadonlySet<string>
  onToggleLeague: (code: string) => void
  onOpen: (match: Match) => void
  onNavigate: (route: Route) => void
}

/** The matches of one day, grouped by league. Leagues without a match that day aren't listed here. */
function MatchList({
  dayOffset, onDayChange, filter, onFilterChange, leagues, loaded, completeness, missingLeagues, offline, error, onRetry, recentGoals,
  collapsed, onToggleLeague, onOpen, onNavigate,
}: MatchListProps) {
  const { t } = useI18n()
  // A server that has just started may answer before it has any matches itself: that isn't a day without matches yet.
  const isWaiting = leagues.length === 0 && (!loaded || completeness === 'Loading')
  // It is taking long: most likely the server is waking up.
  const { slowStart, restart: waitAgain } = useSlowStart(isWaiting)
  const isToday = dayOffset === 0

  // On top what is the visitor's own: pinned matches, favourite teams, the clubs of followed players. Then the leagues,
  // the favourite ones first.
  const { favorites } = useFavorites()
  const { showOdds } = useShowOdds()
  const { isHidden } = useSpoilers()
  const shown = useMemo(() => pinFavorites(filterLeagues(leagues, filter), favorites), [leagues, filter, favorites])
  // Whoever moved to another club is asked about once the day's matches are there; until then the club known last counts.
  const { ids: pinnedIds } = usePins()
  const playerDetails = usePlayerDetails(favorites.players, favorites.players.length > 0 && !isWaiting)
  const personal = personalMatches(shown.leagues, shown.teamMatches, pinnedIds, favorites.players.map(({ playerId, name, team }) => {
    const details = playerDetails.of(playerId)
    return { name: details?.name ?? name, teamId: (details ? details.team : team)?.id }
  }))
  const sections = [
    { title: t.matchList.pinned, icon: <PinIcon filled size={16} className="league__star" />, matches: personal.pinned },
    { title: t.matchList.yourTeams, icon: <StarIcon filled size={16} className="league__star" />, matches: personal.teams },
    { title: t.matchList.yourPlayers, icon: <UserIcon size={16} className="league__star" />, matches: personal.players },
  ].filter(({ matches }) => matches.length > 0)
  const updated = latestUpdate(leagues)

  const emptyTitle = {
    all: isToday ? t.matchList.noneToday : t.matchList.noneThatDay,
    live: t.matchList.noneLive,
    upcoming: t.matchList.noneUpcoming,
    finished: t.matchList.noneFinished,
  }[filter]

  return (
    <>
      <section className="toolbar" aria-label={t.matchList.choose}>
        <MatchFilters active={filter} liveCount={countLive(leagues)} onChange={onFilterChange} />
        <DateNav offset={dayOffset} onChange={onDayChange} />
      </section>

      {/* Goals are said aloud; the minutes that tick on are not. */}
      <p className="visually-hidden" role="status">
        {leagues.flatMap(league => league.matches).filter(match => recentGoals.has(match.id) && match.score && !isHidden(match)).map(match => (
          <span key={match.id}>{t.matchList.goalNews(match.homeTeam.name, t.matchList.score(match.score!.home, match.score!.away), match.awayTeam.name)} </span>
        ))}
      </p>

      {/* While another day loads, the previous one stays visible but dimmed. */}
      <main id="main-content" className={loaded ? undefined : 'is-loading'} aria-busy={!loaded}>
        {slowStart === 'waking' && <p className="notice" role="status">{t.matchList.waking}</p>}
        {slowStart === 'timedOut' && (
          <p className="notice notice--error" role="alert">
            <AlertTriangleIcon size={16} />{t.matchList.noAnswer}{' '}
            <button className="notice__retry" onClick={() => { waitAgain(); onRetry() }}>{t.common.tryAgain}</button>
          </p>
        )}
        {slowStart === 'no' && error && (offline || !loaded) && (
          <p className="notice notice--error" role="alert"><AlertTriangleIcon size={16} />{t.matchList.cantReach(error)}</p>
        )}
        {isWaiting ? (
          <MatchListSkeleton />
        ) : shown.leagues.length === 0 ? (completeness === 'Complete' || leagues.length > 0) && (
          <div className="panel">
            <EmptyState
              icon={<CalendarIcon size={28} />}
              title={emptyTitle}
              hint={filter === 'live' ? t.matchList.hintLive : filter === 'all' ? t.matchList.hintOther : undefined}
            />
            {filter !== 'all' && <button className="button button--center" onClick={() => onFilterChange('all')}>{t.matchList.showAll}</button>}
          </div>
        ) : (
          <>
            {sections.map(({ title, icon, matches }) => (
              <section key={title} className="league" aria-label={title}>
                <header className="league__header">
                  <h2>{icon} {title}</h2>
                </header>
                <ul className="league__matches">
                  {matches.map(match => (
                    <MatchRow
                      key={match.id}
                      match={match}
                      justScored={recentGoals.has(match.id)}
                      showOdds={showOdds}
                      players={personal.names.get(match.id)}
                      onOpen={onOpen}
                    />
                  ))}
                </ul>
              </section>
            ))}
            {shown.leagues.map(league => (
              <LeagueSection
                key={league.code}
                league={league}
                recentGoals={recentGoals}
                showOdds={showOdds}
                collapsed={collapsed.has(league.code)}
                onToggle={onToggleLeague}
                onOpen={onOpen}
                onNavigate={onNavigate}
              />
            ))}
          </>
        )}
        {loaded && !isWaiting && completeness === 'Loading' && <p className="notice notice--more" role="status">{t.matchList.moreComing}</p>}
        {loaded && completeness === 'Partial' && <MissingLeagues codes={missingLeagues} />}
        {updated && <p className="league__updated">{t.matchList.updated(formatTime(updated))}</p>}
      </main>
    </>
  )
}

function MatchFilters({ active, liveCount, onChange }: { active: MatchFilter; liveCount: number; onChange: (filter: MatchFilter) => void }) {
  const { t } = useI18n()

  return (
    <div className="filters" role="group" aria-label={t.matchList.filter}>
      {matchFilters.map(filter => (
        <button
          key={filter}
          className={filter === 'live' && liveCount > 0 ? 'filters__item filters__item--live' : 'filters__item'}
          aria-pressed={filter === active}
          onClick={() => onChange(filter)}
        >
          {filter === 'live' && liveCount > 0 && <span className="filters__dot" aria-hidden />}
          {t.matchList.filters[filter]}{filter === 'live' && ` ${liveCount}`}
        </button>
      ))}
    </div>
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
          <Skeleton rows={rows} height={62} />
        </section>
      ))}
    </div>
  )
}
