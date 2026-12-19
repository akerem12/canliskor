import { useEffect, useRef, useState } from 'react'
import { isAbortError, searchTeams } from '../api/http'
import type { TeamSearchResult } from '../api/types'
import { FavoriteButton } from '../favorites/FavoriteButton'
import { localizeNames, searchQueryFor } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { EmptyState, Skeleton, TeamLogo } from './common'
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

/** Finds any team of the followed leagues by name; a result opens the team's page. */
export function TeamSearchBox({ onNavigate, compact = false }: { onNavigate: (route: Route) => void; compact?: boolean }) {
  const { t, language } = useI18n()
  const [text, setText] = useState('')
  const [open, setOpen] = useState(false)
  const [found, setFound] = useState<Found | null>(null)
  const [attempt, setAttempt] = useState(0)
  const rootRef = useRef<HTMLDivElement>(null)
  const query = text.trim()
  const searching = query.length >= MinQueryLength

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
    if (!compact || !open) return
    const onPointerDown = (event: PointerEvent) => {
      if (rootRef.current && !rootRef.current.contains(event.target as Node)) {
        setOpen(false)
      }
    }
    document.addEventListener('pointerdown', onPointerDown)
    return () => document.removeEventListener('pointerdown', onPointerDown)
  }, [compact, open])

  // Results of an earlier query aren't this query's results.
  const current = localizeNames(searching && found?.query === query ? found : null, language)

  const retry = () => {
    setFound(null)
    setAttempt(n => n + 1)
  }

  const showResults = searching && (!compact || open)

  return (
    <div ref={rootRef} className={compact ? 'search search--compact' : 'search'}>
      <div className="search__field">
        <SearchIcon size={compact ? 15 : 16} className="search__icon" />
        <input
          className="search__input"
          type="search"
          value={text}
          onFocus={() => setOpen(true)}
          onChange={e => {
            setText(e.target.value)
            setOpen(true)
          }}
          onKeyDown={e => {
            if (e.key === 'Escape') {
              if (compact) setOpen(false)
              else if (text) setText('')
            }
          }}
          placeholder={t.search.placeholder}
          aria-label={t.search.label}
          autoComplete="off"
        />
        {text && (
          <button
            type="button"
            className="search__clear"
            onClick={() => {
              setText('')
              setOpen(false)
            }}
            aria-label={t.common.clear}
          >
            <CloseIcon size={14} />
          </button>
        )}
      </div>

      {showResults && (
        <div className={compact ? 'search__results search__results--popover' : 'search__results'} aria-live="polite" aria-busy={current === null}>
          {current === null && <Skeleton rows={3} height={30} />}
          {current?.error && <EmptyState icon={<AlertTriangleIcon size={28} />} title={t.search.unavailable} hint={t.search.unavailableHint} onRetry={retry} />}
          {current?.results?.length === 0 && (
            <EmptyState icon={<SearchIcon size={28} />} title={t.search.none(query)} hint={t.search.noneHint} />
          )}
          {current?.results && current.results.length > 0 && (
            <ul className="search__list">
              {current.results.map(({ league, team }) => (
                <li key={`${league.code}/${team.id}`}>
                  <button
                    className="search__item"
                    onClick={() => {
                      onNavigate({ view: 'team', leagueCode: league.code, teamId: team.id })
                      if (compact) {
                        setOpen(false)
                        setText('')
                      }
                    }}
                  >
                    <TeamLogo team={team} size={24} />
                    <span className="search__name">{team.name}</span>
                    <span className="search__league">{league.name}</span>
                  </button>
                  <FavoriteButton team={{ leagueCode: league.code, teamId: team.id, name: team.name, logoUrl: team.logoUrl }} />
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </div>
  )
}
