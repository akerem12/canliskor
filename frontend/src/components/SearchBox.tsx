import { useEffect, useId, useRef, useState } from 'react'
import type { KeyboardEvent, ReactNode } from 'react'
import { getCompetitions, isAbortError, searchTeams } from '../api/http'
import type { Team, TeamSearchResult } from '../api/types'
import { useFetch } from '../api/useFetch'
import { FavoriteButton } from '../favorites/FavoriteButton'
import { useFavorites } from '../favorites/useFavorites'
import { findLeagues, localizeNames, searchQueryFor } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { EmptyState, LeagueMark, Skeleton, TeamLogo } from './common'
import { AlertTriangleIcon, CloseIcon, SearchIcon } from './Icons'

/** The server ignores shorter queries. */
const MinQueryLength = 2
/** Wait this long after the last keystroke before asking the server. */
const DebounceMs = 300

interface Found {
  query: string
  results: TeamSearchResult[] | null
  error: boolean
}

interface Props {
  /** "header": the results drop down over the page. "sheet": in a window of its own. "page": in the page, without the favourites. */
  variant: 'header' | 'sheet' | 'page'
  onNavigate: (route: Route) => void
}

/** Finds teams of the followed leagues, and the leagues themselves, by name; before anything is typed it offers the favourites. */
export function SearchBox({ variant, onNavigate }: Props) {
  const { t, language } = useI18n()
  const resultsId = useId()
  const [text, setText] = useState('')
  const [open, setOpen] = useState(false)
  const [found, setFound] = useState<Found | null>(null)
  const [attempt, setAttempt] = useState(0)
  const rootRef = useRef<HTMLDivElement>(null)
  const inputRef = useRef<HTMLInputElement>(null)
  const query = text.trim()
  const searching = query.length >= MinQueryLength
  const dropsDown = variant === 'header'

  useEffect(() => {
    if (!searching) return
    const controller = new AbortController()
    const timer = setTimeout(() => {
      searchTeams(searchQueryFor(query, language), controller.signal).then(
        results => {
          if (!controller.signal.aborted) setFound({ query, results, error: false })
        },
        (e: unknown) => {
          if (!controller.signal.aborted && !isAbortError(e)) setFound({ query, results: null, error: true })
        },
      )
    }, DebounceMs)
    return () => {
      clearTimeout(timer)
      controller.abort()
    }
  }, [query, searching, language, attempt])

  useEffect(() => {
    if (!dropsDown || !open) return
    const onPointerDown = (event: PointerEvent) => {
      if (!rootRef.current?.contains(event.target as Node)) setOpen(false)
    }
    document.addEventListener('pointerdown', onPointerDown)
    return () => document.removeEventListener('pointerdown', onPointerDown)
  }, [dropsDown, open])

  // Results of an earlier query aren't this query's results.
  const current = localizeNames(searching && found?.query === query ? found : null, language)
  const showsResults = dropsDown ? open : variant === 'sheet' || searching

  const go = (route: Route) => {
    setText('')
    setOpen(false)
    onNavigate(route)
  }

  const onKeyDown = (event: KeyboardEvent) => {
    const input = inputRef.current
    if (event.key === 'Escape' && dropsDown && open) {
      // The first one closes the results, the next one, in the field, clears it.
      event.preventDefault()
      // In this order: the field opens them whenever it gets the focus.
      input?.focus()
      setOpen(false)
      return
    }

    const results = [...rootRef.current?.querySelectorAll<HTMLElement>('[data-result]') ?? []]
    const at = results.indexOf(document.activeElement as HTMLElement)
    if (event.key === 'ArrowDown') {
      event.preventDefault()
      if (dropsDown && !open) setOpen(true)
      else results[Math.min(at + 1, results.length - 1)]?.focus()
    } else if (event.key === 'ArrowUp' && at >= 0) {
      event.preventDefault()
      if (at === 0) input?.focus()
      else results[at - 1].focus()
    } else if (event.key === 'Enter' && event.target === input && searching && current !== null) {
      event.preventDefault()
      results[0]?.click()
    }
  }

  return (
    <div
      ref={rootRef}
      className={`search search--${variant}`}
      role="search"
      onKeyDown={onKeyDown}
      onBlur={event => {
        if (dropsDown && event.relatedTarget && !event.currentTarget.contains(event.relatedTarget)) setOpen(false)
      }}
    >
      <div className="search__field">
        <SearchIcon size={17} className="search__icon" />
        <input
          ref={inputRef}
          className="search__input"
          type="search"
          value={text}
          data-search
          onFocus={() => setOpen(true)}
          onClick={() => setOpen(true)}
          onChange={event => {
            setText(event.target.value)
            setOpen(true)
          }}
          placeholder={t.search.placeholder}
          aria-label={t.search.label}
          aria-controls={resultsId}
          autoComplete="off"
          enterKeyHint="search"
        />
        {text
          ? (
            <button
              className="search__clear"
              aria-label={t.common.clear}
              onClick={() => {
                setText('')
                inputRef.current?.focus()
              }}
            >
              <CloseIcon size={14} />
            </button>
          )
          : dropsDown && <kbd className="search__key" aria-hidden>/</kbd>}
      </div>

      <div id={resultsId}>
        {showsResults && (
          <div className="search__results" aria-busy={searching && current === null}>
            {searching
              ? <Results query={query} current={current} onGo={go} onRetry={() => { setFound(null); setAttempt(n => n + 1) }} />
              : <Favourites onGo={go} />}
          </div>
        )}
      </div>
    </div>
  )
}

function Group({ title, children }: { title: string; children: ReactNode }) {
  const titleId = useId()
  return (
    <section aria-labelledby={titleId}>
      <h3 id={titleId} className="search__title">{title}</h3>
      <ul className="search__list">{children}</ul>
    </section>
  )
}

function TeamItem({ team, leagueCode, leagueName, onGo }: { team: Team; leagueCode: string; leagueName?: string; onGo: (route: Route) => void }) {
  return (
    <li>
      <button className="search__item" data-result onClick={() => onGo({ view: 'team', leagueCode, teamId: team.id })}>
        <TeamLogo team={team} size={24} />
        <span className="search__name">{team.name}</span>
        {leagueName && <span className="search__league">{leagueName}</span>}
      </button>
      <FavoriteButton team={{ leagueCode, teamId: team.id, name: team.name, logoUrl: team.logoUrl }} />
    </li>
  )
}

function LeagueItem({ league, onGo }: { league: { code: string; name: string }; onGo: (route: Route) => void }) {
  return (
    <li>
      <button className="search__item" data-result onClick={() => onGo({ view: 'league', leagueCode: league.code })}>
        <LeagueMark code={league.code} size={24} />
        <span className="search__name">{league.name}</span>
      </button>
      <FavoriteButton league={{ code: league.code, name: league.name }} />
    </li>
  )
}

function Favourites({ onGo }: { onGo: (route: Route) => void }) {
  const { t } = useI18n()
  const { favorites } = useFavorites()
  if (favorites.teams.length === 0 && favorites.leagues.length === 0) return <p className="search__hint">{t.search.hint}</p>

  return (
    <Group title={t.nav.favourites}>
      {favorites.teams.map(({ teamId, leagueCode, name, logoUrl }) => (
        <TeamItem key={teamId} team={{ id: teamId, name, shortName: name, logoUrl }} leagueCode={leagueCode} onGo={onGo} />
      ))}
      {favorites.leagues.map(league => <LeagueItem key={league.code} league={league} onGo={onGo} />)}
    </Group>
  )
}

function Results({ query, current, onGo, onRetry }: { query: string; current: Found | null; onGo: (route: Route) => void; onRetry: () => void }) {
  const { t, language } = useI18n()
  const competitions = useFetch('competitions', getCompetitions)
  const leagues = findLeagues(competitions.data ?? [], query, language)
  const teams = current?.results ?? []
  const isDone = current !== null

  return (
    <>
      <p className="visually-hidden" role="status">
        {isDone && !current.error && (teams.length + leagues.length > 0 ? t.search.count(teams.length + leagues.length) : t.search.none(query))}
      </p>
      {leagues.length > 0 && <Group title={t.search.leagues}>{leagues.map(league => <LeagueItem key={league.code} league={league} onGo={onGo} />)}</Group>}
      {!isDone && <Skeleton rows={3} height={30} />}
      {current?.error && <EmptyState icon={<AlertTriangleIcon size={26} />} title={t.search.unavailable} hint={t.search.unavailableHint} onRetry={onRetry} />}
      {teams.length > 0 && (
        <Group title={t.search.teams}>
          {teams.map(({ league, team }) => <TeamItem key={`${league.code}/${team.id}`} team={team} leagueCode={league.code} leagueName={league.name} onGo={onGo} />)}
        </Group>
      )}
      {isDone && !current.error && teams.length === 0 && leagues.length === 0 && (
        <EmptyState icon={<SearchIcon size={26} />} title={t.search.none(query)} hint={t.search.noneHint} />
      )}
    </>
  )
}
