import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { TransferCard } from '../account/TransferCard'
import { useAccountData } from '../account/useAccountData'
import { TeamAlertsNotice } from '../alerts/AlertControls'
import { describeError, getCompetitions, getMatchFeed, isAbortError } from '../api/http'
import type { Team } from '../api/types'
import { isInPlay } from '../api/types'
import { useFetch } from '../api/useFetch'
import { OddsStrip } from '../components/Odds'
import { EmptyState, HiddenScore, LeagueLogo, Skeleton, TeamLogo } from '../components/common'
import { CalendarIcon, MapPinIcon, StarIcon } from '../components/Icons'
import { TabBar } from '../components/TabBar'
import { localizeNames } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import { useShowOdds } from '../oddsPreference'
import type { Route } from '../route'
import { favoritesTabs } from '../route'
import { useSpoilers } from '../spoilers'
import { formatKickoff, formatMatchDate, isTimeSet } from '../time'
import { tabFromUrl, writeTabToUrl } from '../urlTab'
import type { Favorites, FavoriteTeam } from './favorites'
import type { FeedFilter, FeedItem } from './feed'
import { buildFeed, feedRequest, filterFeed, missingFavorites, partitionFeed } from './feed'
import type { LoadedFeed } from './feedCache'
import { feedCache } from './feedCache'
import { NotificationHistory } from './HistoryTab'
import { FollowedPlayers } from './PlayersTab'
import { isSilent } from './followedPlayers'
import { useFavorites } from './useFavorites'

/** How many matches show at first, and how many more each "Show more" adds. */
const PageSize = 20

/**
 * Loads the previous, live and upcoming matches of every favourite, all in one request. One favourite failing doesn't
 * hide the others: what loaded is shown, and the page says which ones are missing.
 */
function useFavoriteMatches(favorites: Favorites) {
  const { language, t } = useI18n()
  const key = JSON.stringify([favorites.teams.map(team => `${team.leagueCode}/${team.teamId}`), favorites.leagues.map(l => l.code)])
  const [loaded, setLoaded] = useState<LoadedFeed | null>(() => feedCache.get(key) ?? null)
  const [failure, setFailure] = useState<{ key: string; error: unknown } | null>(null)
  const [attempt, setAttempt] = useState(0)

  useEffect(() => {
    const cached = feedCache.get(key)
    if (cached) {
      setLoaded(cached)
      return
    }

    // Nothing starred: nothing to ask.
    const wanted = feedRequest(favorites)
    if (wanted.teams.length === 0 && wanted.leagues.length === 0) {
      setLoaded({ key, feed: [], failed: missingFavorites(favorites, wanted, { missingTeams: [], missingLeagues: [] }) })
      return
    }

    const controller = new AbortController()
    getMatchFeed(wanted, controller.signal).then(
      answer => {
        if (controller.signal.aborted) return
        const next = { key, feed: buildFeed(answer), failed: missingFavorites(favorites, wanted, answer) }
        if (next.failed.length === 0) feedCache.set(key, next)
        setLoaded(next)
        setFailure(null)
      },
      (error: unknown) => {
        if (!controller.signal.aborted && !isAbortError(error)) setFailure({ key, error })
      },
    )
    return () => controller.abort()
    // `key` stands for the favourites: the same ids mean the same request.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, attempt])

  const current = loaded?.key === key ? loaded : null
  const error = failure?.key === key && !current ? describeError(failure.error, t) : null
  const feed = useMemo(() => (current ? localizeNames(current.feed, language) : []), [current, language])
  return {
    loading: current === null && error === null,
    error,
    feed,
    failed: current?.failed ?? [],
    retry: () => {
      setLoaded(null)
      setFailure(null)
      setAttempt(n => n + 1)
    },
  }
}

/** The visitor's favourites: the matches of their teams and leagues, the players they follow, and what they were notified about. */
export function FavoritesPage({ onNavigate, onSearch }: { onNavigate: (route: Route) => void; onSearch: () => void }) {
  const { t } = useI18n()
  const { favorites, status } = useFavorites()
  const { refresh } = useAccountData()
  const [chosenTab, setChosenTab] = useState(() => tabFromUrl(favoritesTabs))
  const noMatches = favorites.teams.length === 0 && favorites.leagues.length === 0
  // Whoever only follows players finds them at once.
  const tab = chosenTab ?? (noMatches && favorites.players.length > 0 ? 'players' : 'matches')

  useEffect(() => {
    document.title = `${t.favourites.title} · CanlıSkor`
  }, [t.favourites.title])

  if (status !== 'ready') {
    return (
      <main id="main-content" className="page" aria-label={t.favourites.title}>
        <h2 className="page__title">{t.favourites.title}</h2>
        <div className="panel" aria-busy={status === 'loading'}>
          {status === 'failed' && (
            <p className="notice notice--error" role="alert">
              {t.favourites.accountFailed}{' '}
              <button className="notice__retry" onClick={() => void refresh()}>{t.common.tryAgain}</button>
            </p>
          )}
          <Skeleton rows={6} height={54} />
        </div>
      </main>
    )
  }

  return (
    <main id="main-content" className="page" aria-label={t.favourites.title}>
      <h2 className="page__title">{t.favourites.title}</h2>
      <TransferCard />
      <TeamAlertsNotice count={favorites.teams.length + favorites.players.filter(player => !isSilent(player)).length} />
      <TabBar
        options={favoritesTabs.map(id => ({ id, label: t.favourites.tabs[id] }))}
        active={tab}
        onChange={next => {
          setChosenTab(next)
          writeTabToUrl(next)
        }}
        ariaLabel={t.favourites.tabsLabel}
        idPrefix="favorites"
      />
      <div role="tabpanel" id={`favorites-panel-${tab}`} aria-labelledby={`favorites-tab-${tab}`}>
        {tab === 'history' ? <NotificationHistory onNavigate={onNavigate} />
          : tab === 'players' ? <FollowedPlayers onSearch={onSearch} />
          : !noMatches ? <FavoriteMatches onNavigate={onNavigate} />
          : (
            <div className="panel">
              <EmptyState
                icon={<StarIcon size={28} />}
                title={t.favourites.emptyTitle}
                hint={t.favourites.emptyHint}
              />
              <div className="panel__actions">
                <button className="button button--primary" onClick={onSearch}>{t.favourites.search}</button>
                <button className="button" onClick={() => onNavigate({ view: 'leagues' })}>{t.favourites.browse}</button>
              </div>
            </div>
          )}
      </div>
    </main>
  )
}

/**
 * A bar of the favourite teams and leagues for quick access and filtering, and below it a scrollable timeline starting
 * on upcoming/live matches with previous results a scroll up.
 */
function FavoriteMatches({ onNavigate }: { onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const { favorites } = useFavorites()
  const [filter, setFilter] = useState<FeedFilter>(null)
  const [previousShown, setPreviousShown] = useState(PageSize)
  const [upcomingShown, setUpcomingShown] = useState(PageSize)
  const { loading, error, feed, failed, retry } = useFavoriteMatches(favorites)
  const followed = useFetch('competitions', getCompetitions)

  const scrollRef = useRef<HTMLDivElement>(null)
  const upcomingAnchorRef = useRef<HTMLLIElement>(null)
  const prependHeightRef = useRef<number | null>(null)

  // A favourite that was just removed can't stay selected.
  const activeFilter = filter && (filter.kind === 'team'
    ? favorites.teams.some(t => t.teamId === filter.teamId)
    : favorites.leagues.some(l => l.code === filter.code)) ? filter : null
  const activeFilterKey = activeFilter
    ? (activeFilter.kind === 'team' ? `t:${activeFilter.teamId}` : `l:${activeFilter.code}`)
    : 'all'

  const matches = useMemo(() => filterFeed(feed, activeFilter), [feed, activeFilter])
  const { previous, upcoming } = useMemo(() => partitionFeed(matches), [matches])
  const visiblePrevious = previous.slice(-previousShown)
  const hiddenPreviousCount = previous.length - visiblePrevious.length
  const visibleUpcoming = upcoming.slice(0, upcomingShown)
  const hasPrevious = visiblePrevious.length > 0
  const hasUpcoming = visibleUpcoming.length > 0

  // Land directly on the upcoming/live section while letting the most recent result peek above the divider.
  useLayoutEffect(() => {
    const el = scrollRef.current
    if (loading || !el) return
    if (hasPrevious && hasUpcoming && upcomingAnchorRef.current) {
      const top = upcomingAnchorRef.current.getBoundingClientRect().top - el.getBoundingClientRect().top + el.scrollTop
      el.scrollTop = Math.max(0, top - 32)
    } else if (hasPrevious && !hasUpcoming) {
      el.scrollTop = el.scrollHeight
    } else {
      el.scrollTop = 0
    }
  }, [loading, activeFilterKey, hasPrevious, hasUpcoming])

  // Keep the currently visible match pinned when older matches are prepended above it.
  useLayoutEffect(() => {
    const el = scrollRef.current
    const prevHeight = prependHeightRef.current
    if (prevHeight === null || !el) return
    el.scrollTop += el.scrollHeight - prevHeight
    prependHeightRef.current = null
  }, [previousShown])

  const pick = (next: FeedFilter) => {
    setFilter(next)
    setPreviousShown(PageSize)
    setUpcomingShown(PageSize)
  }
  const loadEarlier = () => {
    prependHeightRef.current = scrollRef.current?.scrollHeight ?? null
    setPreviousShown(n => n + PageSize)
  }

  const followedCodes = followed.data ? new Set(followed.data.map(c => c.code)) : undefined
  const favoriteLeagueOf = new Map(favorites.teams.map(t => [t.teamId, t.leagueCode]))
  const renderCard = (item: FeedItem) => (
    <FeedCard
      key={item.match.id}
      item={item}
      // A team's page needs a league the site follows: the one it was starred in, else the match's own.
      teamLeague={team => favoriteLeagueOf.get(team.id) ?? (followedCodes?.has(item.match.leagueCode) ? item.match.leagueCode : undefined)}
      canOpenMatch={followedCodes?.has(item.match.leagueCode) ?? true}
      onNavigate={onNavigate}
    />
  )

  return (
    <>
      <QuickBar favorites={favorites} filter={activeFilter} onPick={pick} onNavigate={onNavigate} />

      <section className="panel" aria-label={hasPrevious ? t.favourites.matches : t.favourites.upcoming} aria-busy={loading}>
        <div className="feed__head">
          <h3 className="panel__title">{hasPrevious ? t.favourites.matches : t.favourites.upcoming}</h3>
          {hasPrevious && <span className="feed__hint">{t.favourites.scrollUpHint}</span>}
        </div>

        {(error || failed.length > 0) && (
          <p className="notice notice--error" role="alert">
            {error ? t.matchList.cantReach(error) : t.favourites.failed(failed.join(', '))}{' '}
            <button className="notice__retry" onClick={retry}>{t.common.tryAgain}</button>
          </p>
        )}

        {loading ? (
          <Skeleton rows={6} height={54} />
        ) : matches.length === 0 ? (
          !error && failed.length === 0 && (
            <EmptyState
              icon={<CalendarIcon size={28} />}
              title={t.favourites.nothingPlanned}
              hint={activeFilter ? t.favourites.nothingForThis : t.favourites.nothingForAny}
            />
          )
        ) : (
          <div ref={scrollRef} className={hasPrevious ? 'feed__scroll' : undefined}>
            {hiddenPreviousCount > 0 && (
              <button className="fixtures__earlier" onClick={loadEarlier}>
                <span aria-hidden>↑</span> {t.team.earlierMatches(hiddenPreviousCount)}
              </button>
            )}
            <ul className="feed">
              {visiblePrevious.map(renderCard)}
              {hasPrevious && hasUpcoming && (
                <li ref={upcomingAnchorRef} className="fixtures__divider feed__divider">{t.team.upcomingDivider}</li>
              )}
              {visibleUpcoming.map(renderCard)}
            </ul>
            {upcoming.length > upcomingShown && (
              <button className="more" onClick={() => setUpcomingShown(n => n + PageSize)}>
                {t.favourites.showMore(upcoming.length - upcomingShown)}
              </button>
            )}
          </div>
        )}
      </section>
    </>
  )
}

/** The favourites as a row of chips that scrolls sideways. A chip narrows the list to that team or league. */
function QuickBar({ favorites, filter, onPick, onNavigate }: {
  favorites: Favorites
  filter: FeedFilter
  onPick: (filter: FeedFilter) => void
  onNavigate: (route: Route) => void
}) {
  const { t } = useI18n()
  const selectedTeam = filter?.kind === 'team' ? favorites.teams.find(t => t.teamId === filter.teamId) : undefined
  const selectedLeague = filter?.kind === 'league' ? favorites.leagues.find(l => l.code === filter.code) : undefined

  return (
    <>
      <div className="quickbar" role="toolbar" aria-label={t.favourites.filterBy}>
        <button className={filter === null ? 'chip chip--active' : 'chip'} aria-pressed={filter === null} onClick={() => onPick(null)}>
          {t.favourites.all}
        </button>
        {favorites.teams.map(team => {
          const active = filter?.kind === 'team' && filter.teamId === team.teamId
          return (
            <button
              key={team.teamId}
              className={active ? 'chip chip--active' : 'chip'}
              aria-pressed={active}
              // A second click on the selected chip shows everything again.
              onClick={() => onPick(active ? null : { kind: 'team', teamId: team.teamId })}
            >
              <TeamLogo team={asTeam(team)} size={22} />
              {team.name}
            </button>
          )
        })}
        {favorites.leagues.map(league => {
          const active = filter?.kind === 'league' && filter.code === league.code
          return (
            <button
              key={league.code}
              className={active ? 'chip chip--active' : 'chip'}
              aria-pressed={active}
              onClick={() => onPick(active ? null : { kind: 'league', code: league.code })}
            >
              <LeagueLogo code={league.code} size={18} />
              {league.name}
            </button>
          )
        })}
      </div>

      {selectedTeam && (
        <button className="quickbar__open" onClick={() => onNavigate({ view: 'team', leagueCode: selectedTeam.leagueCode, teamId: selectedTeam.teamId })}>
          {t.favourites.openTeam(selectedTeam.name)}
        </button>
      )}
      {selectedLeague && (
        <button className="quickbar__open" onClick={() => onNavigate({ view: 'league', leagueCode: selectedLeague.code })}>
          {t.favourites.openLeague(selectedLeague.name)}
        </button>
      )}
    </>
  )
}

const asTeam = (favorite: FavoriteTeam): Team =>
  ({ id: favorite.teamId, name: favorite.name, shortName: favorite.name, logoUrl: favorite.logoUrl })

/** One upcoming match: when, which competition, who, where; clicking the card opens the match page. */
function FeedCard({ item, teamLeague, canOpenMatch, onNavigate }: {
  item: FeedItem
  /** The league under which a team's page can be opened (used when the match itself isn't in a followed competition). */
  teamLeague: (team: Team) => string | undefined
  canOpenMatch: boolean
  onNavigate: (route: Route) => void
}) {
  const { t } = useI18n()
  const { showOdds } = useShowOdds()
  const { match, leagueName } = item
  const isHidden = useSpoilers().isHidden(match)
  const live = isInPlay(match.status)
  const finished = match.status === 'Finished'
  const statusLabel = match.status === 'HalfTime' ? t.status.halfTimeShort
    : match.status === 'Live' ? (match.clock ?? t.status.live)
    : match.status === 'Finished' ? t.status.fullTimeShort
    : match.status === 'Postponed' ? t.status.postponedShort
    : match.status === 'Cancelled' ? t.status.cancelledShort
    : null

  const side = (team: Team, align: 'home' | 'away') => {
    const content = (
      <>
        <TeamLogo team={team} size={28} />
        <span className="feed__name">{team.name}</span>
      </>
    )
    if (canOpenMatch) {
      return <span className={`feed__team feed__team--${align}`}>{content}</span>
    }
    const leagueCode = teamLeague(team)
    return leagueCode ? (
      <button className={`feed__team feed__team--${align}`} onClick={() => onNavigate({ view: 'team', leagueCode, teamId: team.id })} title={t.favourites.teamPage(team.name)}>
        {content}
      </button>
    ) : (
      <span className={`feed__team feed__team--${align}`}>{content}</span>
    )
  }

  const content = (
    <>
      <span className="feed__meta">
        <span className="feed__league">
          <LeagueLogo code={match.leagueCode} size={15} />
          <span>{leagueName}</span>
        </span>
        <span>{formatMatchDate(match.kickoff, t)}</span>
      </span>
      <span className="feed__teams">
        {side(match.homeTeam, 'home')}
        <span className={match.score || isTimeSet(match) ? 'feed__time' : 'feed__time feed__time--open'}>
          {isHidden ? <HiddenScore /> : match.score ? `${match.score.home} - ${match.score.away}` : formatKickoff(match, t)}
          {statusLabel && <span className={live ? 'feed__live' : 'feed__status'}>{statusLabel}</span>}
        </span>
        {side(match.awayTeam, 'away')}
      </span>
      {showOdds && match.status === 'Scheduled' && match.odds && <OddsStrip odds={match.odds} className="feed__odds" />}
      {(match.venue || canOpenMatch) && (
        <span className="feed__foot">
          <span className="feed__venue">{match.venue ? <><MapPinIcon size={12} /> {match.venue}</> : ''}</span>
          {canOpenMatch && <span className="feed__open" aria-hidden>{t.favourites.matchPage}</span>}
        </span>
      )}
    </>
  )

  const cardClasses = [
    'feed__card',
    live && 'feed__card--live',
    finished && 'feed__card--finished',
    canOpenMatch ? 'feed__card--clickable' : 'feed__card--static',
  ].filter(Boolean).join(' ')

  return (
    <li>
      {canOpenMatch ? (
        <button
          className={cardClasses}
          onClick={() => onNavigate({ view: 'match', leagueCode: match.leagueCode, matchId: match.id })}
        >
          {content}
        </button>
      ) : (
        <div className={cardClasses} title={t.team.notFollowed}>
          {content}
        </div>
      )}
    </li>
  )
}
