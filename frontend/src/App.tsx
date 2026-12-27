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
import { AlertTriangleIcon, BallIcon, CalendarIcon, FlagIcon, SearchIcon, StarIcon, TrophyIcon } from './components/Icons'
import { LeagueSection } from './components/LeagueSection'
import { LeftSidebar } from './components/LeftSidebar'
import { MatchRow } from './components/MatchRow'
import { Notice } from './components/Notice'
import { RightRail } from './components/RightRail'
import { SearchBox } from './components/SearchBox'
import { SearchSheet } from './components/SearchSheet'
import { SettingsMenu, ThemeButton } from './components/SettingsMenu'
import { pinFavorites } from './favorites/pinned'
import { useFavorites } from './favorites/useFavorites'
import { useI18n } from './i18n/useI18n'
import { isStale } from './live/liveSession'
import { useSlowStart } from './live/slowStart'
import { useLiveScores } from './live/useLiveScores'
import type { MatchFilter } from './matchFilter'
import { countLive, filterLeagues, matchFilters } from './matchFilter'
import { useShowOdds } from './oddsPreference'
import { AccountPage, F1DriverPage, F1Page, F1RacePage, F1TeamPage, FavoritesPage, LeaguePage, LeaguesPage, MatchPage, preloadFootball, PrivacyPage, TeamPage } from './pages'
import { QuickMatchPanel } from './quick/QuickMatchPanel'
import { QuickSheet } from './quick/QuickSheet'
import type { MatchRef } from './quick/selection'
import { findMatch, refOf } from './quick/selection'
import { useQuickMatch } from './quick/useQuickMatch'
import type { Route } from './route'
import { routeFromSearch, routeToSearch, sameRoute } from './route'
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
  /** The match that lay over the list. It is an entry of its own, so that Back closes it. */
  sheet?: MatchRef
}

const historyState = () => (window.history.state ?? {}) as AppHistoryState

interface Place {
  route: Route
  sheet: MatchRef | null
}

const placeFromHistory = (): Place => ({ route: routeFromSearch(window.location.search), sheet: historyState().sheet ?? null })

const rememberScroll = () => window.history.replaceState({ ...historyState(), scroll: window.scrollY } satisfies AppHistoryState, '')

/** The open page, in step with the URL and the browser's Back and Forward. */
function useRoute() {
  const [place, setPlace] = useState(placeFromHistory)
  const returnTo = useRef<number | null>(null)

  useEffect(() => {
    const onPopState = () => {
      returnTo.current = historyState().scroll ?? null
      setPlace(placeFromHistory())
    }
    window.addEventListener('popstate', onPopState)
    return () => window.removeEventListener('popstate', onPopState)
  }, [])

  // Back in the list, as soon as it is as long again as it was.
  useLayoutEffect(() => {
    if (returnTo.current !== null) window.scrollTo({ top: returnTo.current, behavior: 'instant' })
    returnTo.current = null
  }, [place])

  const navigate = useCallback((next: Route) => {
    if (sameRoute(next, routeFromSearch(window.location.search))) return
    const url = window.location.pathname + routeToSearch(next, window.location.search)
    rememberScroll()
    window.history.pushState({ inApp: true } satisfies AppHistoryState, '', url)
    setPlace({ route: next, sheet: null })
    window.scrollTo(0, 0)
  }, [])

  /** Back to where the visitor was. Arrived by a link, there is no such page: the matches of the day instead. */
  const back = useCallback(() => {
    if (historyState().inApp) {
      window.history.back()
    } else {
      const home: Route = { view: 'matches' }
      window.history.replaceState(null, '', window.location.pathname + routeToSearch(home, window.location.search))
      setPlace({ route: home, sheet: null })
    }
  }, [])

  const openSheet = useCallback((sheet: MatchRef) => {
    rememberScroll()
    window.history.pushState({ inApp: true, sheet } satisfies AppHistoryState, '')
    setPlace(current => ({ ...current, sheet }))
  }, [])

  const closeSheet = useCallback(() => {
    if (historyState().sheet) window.history.back()
    else setPlace(current => ({ ...current, sheet: null }))
  }, [])

  return { ...place, navigate, back, openSheet, closeSheet }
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
  const { route, sheet, navigate, back, openSheet, closeSheet } = useRoute()
  const { t, language } = useI18n()
  const hasPanel = useMediaQuery(PanelWidth)
  const hasSidebar = useMediaQuery(SidebarWidth)

  useEffect(() => {
    if (route.view === 'matches') {
      document.title = t.common.siteTitle
    }
  }, [route.view, t.common.siteTitle])

  const { favorites, status: favoritesStatus } = useFavorites()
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
  const besideList = route.view === 'matches'

  // An account's favourites may arrive after the matches, and they decide which match is suggested.
  const canSuggest = loaded && favoritesStatus !== 'loading'
  const quick = useQuickMatch(leagues, date, canSuggest && leagues.length > 0, favorites, hasPanel)
  const { pick } = quick
  const openMatch = useCallback((match: Match) => navigate({ view: 'match', ...refOf(match) }), [navigate])
  const selectMatch = useCallback((match: Match) => {
    pick(match, leagues.find(league => league.code === match.leagueCode)?.name)
    if (!hasPanel) openSheet(refOf(match))
  }, [pick, leagues, hasPanel, openSheet])
  // The sheet may be one from the browser's history, of another match than the last one chosen.
  const sheetMatch = sheet && (findMatch(leagues, sheet) ?? (quick.selected?.matchId === sheet.matchId ? quick.match : undefined))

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
            <SettingsMenu status={status} />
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
              selectedId={hasPanel ? quick.selected?.matchId ?? null : null}
              collapsed={collapsed}
              onToggleLeague={toggleLeague}
              onSelect={selectMatch}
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
          <aside className="aside-col" aria-label={besideList ? t.quick.title : t.rightRail.upcoming}>
            <RightRail
              leagues={leagues}
              isReady={loaded && completeness !== 'Loading'}
              canSuggest={canSuggest}
              route={route}
              quick={besideList && quick.selected && (
                <QuickMatchPanel
                  selected={quick.selected}
                  match={quick.match}
                  isListed={quick.isListed}
                  leagueName={quick.leagueName}
                  isPicked={quick.isPicked}
                  watchMatch={watchMatch}
                  onEngage={quick.engage}
                  onNavigate={navigate}
                />
              )}
              onSelect={besideList ? selectMatch : openMatch}
              onNavigate={navigate}
            />
          </aside>
        )}
      </div>

      {menu('bottomnav')}
      {sheet && besideList && !hasPanel && (
        <QuickSheet
          selected={sheet}
          match={sheetMatch ?? undefined}
          isListed={findMatch(leagues, sheet) !== undefined}
          leagueName={leagueOf(sheet.leagueCode)?.name ?? quick.leagueName}
          isPicked
          watchMatch={watchMatch}
          onNavigate={navigate}
          onClose={closeSheet}
        />
      )}
      {isSearchOpen && <SearchSheet onNavigate={navigate} onClose={() => setIsSearchOpen(false)} />}
      <div className="toasts">
        <Notice />
        <AccountProblem />
      </div>
    </div>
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
  selectedId: string | null
  collapsed: ReadonlySet<string>
  onToggleLeague: (code: string) => void
  onSelect: (match: Match) => void
  onNavigate: (route: Route) => void
}

/** The matches of one day, grouped by league. Leagues without a match that day aren't listed here. */
function MatchList({
  dayOffset, onDayChange, filter, onFilterChange, leagues, loaded, completeness, missingLeagues, offline, error, onRetry, recentGoals,
  selectedId, collapsed, onToggleLeague, onSelect, onNavigate,
}: MatchListProps) {
  const { t } = useI18n()
  // A server that has just started may answer before it has any matches itself: that isn't a day without matches yet.
  const isWaiting = leagues.length === 0 && (!loaded || completeness === 'Loading')
  // It is taking long: most likely the server is waking up.
  const { slowStart, restart: waitAgain } = useSlowStart(isWaiting)
  const isToday = dayOffset === 0

  // Favourite teams' matches on top, favourite leagues first.
  const { favorites } = useFavorites()
  const { showOdds } = useShowOdds()
  const pinned = useMemo(() => pinFavorites(filterLeagues(leagues, filter), favorites), [leagues, filter, favorites])
  const updated = latestUpdate(leagues)

  const emptyTitle = {
    all: isToday ? t.matchList.noneToday : t.matchList.noneThatDay,
    live: t.matchList.noneLive,
    upcoming: t.matchList.noneUpcoming,
    finished: t.matchList.noneFinished,
  }[filter]

  return (
    <>
      <div className="toolbar">
        <MatchFilters active={filter} liveCount={countLive(leagues)} onChange={onFilterChange} />
        <DateNav offset={dayOffset} onChange={onDayChange} />
      </div>

      {/* Goals are said aloud; the minutes that tick on are not. */}
      <p className="visually-hidden" role="status">
        {leagues.flatMap(league => league.matches).filter(match => recentGoals.has(match.id) && match.score).map(match => (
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
        ) : pinned.leagues.length === 0 ? (completeness === 'Complete' || leagues.length > 0) && (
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
            {pinned.teamMatches.length > 0 && (
              <section className="league" aria-label={t.matchList.yourTeams}>
                <header className="league__header">
                  <h2><StarIcon filled size={16} className="league__star" /> {t.matchList.yourTeams}</h2>
                </header>
                <ul className="league__matches">
                  {pinned.teamMatches.map(match => (
                    <MatchRow
                      key={match.id}
                      match={match}
                      justScored={recentGoals.has(match.id)}
                      showOdds={showOdds}
                      selected={selectedId === match.id}
                      onSelect={onSelect}
                    />
                  ))}
                </ul>
              </section>
            )}
            {pinned.leagues.map(league => (
              <LeagueSection
                key={league.code}
                league={league}
                recentGoals={recentGoals}
                showOdds={showOdds}
                selectedId={selectedId}
                collapsed={collapsed.has(league.code)}
                onToggle={onToggleLeague}
                onSelect={onSelect}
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
