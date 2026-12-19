import { useState } from 'react'
import { getCompetitions } from '../api/http'
import type { LeagueMatches } from '../api/types'
import { isInPlay } from '../api/types'
import { useFetch } from '../api/useFetch'
import { useFavorites } from '../favorites/useFavorites'
import { useI18n } from '../i18n/useI18n'
import { countryFlagUrl } from '../leagueCountry'
import type { Route } from '../route'
import { TeamLogo } from './common'
import { GlobeIcon, StarIcon } from './Icons'

interface Props {
  leagues: LeagueMatches[]
  route: Route
  liveCount: number
  onSelectLive: () => void
  onNavigate: (route: Route) => void
}

function LeagueFlag({ code }: { code: string }) {
  const flagUrl = countryFlagUrl(code)
  const [failed, setFailed] = useState<string | null>(null)
  if (flagUrl && failed !== flagUrl) {
    return <img className="rail__flag" src={flagUrl} alt="" width={16} height={16} loading="lazy" onError={() => setFailed(flagUrl)} />
  }
  return <GlobeIcon size={15} className="rail__flag rail__flag--icon" />
}

/** Persistent desktop navigation rail: today's pulse, pinned favourites, and all followed competitions. */
export function LeftSidebar({ leagues, route, liveCount, onSelectLive, onNavigate }: Props) {
  const { t } = useI18n()
  const { favorites } = useFavorites()
  const competitions = useFetch('competitions', getCompetitions)

  const totalMatches = leagues.reduce((sum, league) => sum + league.matches.length, 0)
  const matchCountByCode = new Map(leagues.map(league => [league.code, league.matches.length]))
  const liveCodes = new Set(
    leagues.filter(league => league.matches.some(match => isInPlay(match.status))).map(league => league.code),
  )

  const activeLeagueCode =
    route.view === 'league' || route.view === 'match' || route.view === 'team' ? route.leagueCode : null

  return (
    <div className="rail">
      {/* Today's live pulse summary */}
      <section className="rail-card rail-pulse" aria-label={t.sidebar.playingToday}>
        <button
          className={liveCount > 0 ? 'rail-pulse__item rail-pulse__item--live' : 'rail-pulse__item'}
          onClick={onSelectLive}
        >
          <span className="rail-pulse__num">
            {liveCount > 0 && <span className="pulse" aria-hidden />}
            {liveCount}
          </span>
          <span className="rail-pulse__label">{t.sidebar.liveNow}</span>
        </button>
        <div className="rail-pulse__item">
          <span className="rail-pulse__num">{totalMatches}</span>
          <span className="rail-pulse__label">{t.sidebar.matchesToday}</span>
        </div>
      </section>

      {/* Pinned favourites */}
      <section className="rail-card" aria-label={t.sidebar.yourFavourites}>
        <header className="rail-card__head">
          <h3>
            <StarIcon filled size={13} className="rail-card__star" />
            {t.sidebar.yourFavourites}
          </h3>
        </header>
        {favorites.teams.length === 0 && favorites.leagues.length === 0 ? (
          <p className="rail-card__empty">{t.sidebar.noFavouritesHint}</p>
        ) : (
          <ul className="rail-list">
            {favorites.teams.map(team => {
              const active = route.view === 'team' && route.teamId === team.teamId
              return (
                <li key={`t-${team.teamId}`}>
                  <button
                    className={active ? 'rail-list__item rail-list__item--active' : 'rail-list__item'}
                    onClick={() => onNavigate({ view: 'team', leagueCode: team.leagueCode, teamId: team.teamId })}
                  >
                    <TeamLogo team={{ id: team.teamId, name: team.name, shortName: team.name, logoUrl: team.logoUrl }} size={18} />
                    <span className="rail-list__name">{team.name}</span>
                  </button>
                </li>
              )
            })}
            {favorites.leagues.map(league => {
              const active = activeLeagueCode === league.code && route.view === 'league'
              return (
                <li key={`l-${league.code}`}>
                  <button
                    className={active ? 'rail-list__item rail-list__item--active' : 'rail-list__item'}
                    onClick={() => onNavigate({ view: 'league', leagueCode: league.code })}
                  >
                    <LeagueFlag code={league.code} />
                    <span className="rail-list__name">{league.name}</span>
                    {(matchCountByCode.get(league.code) ?? 0) > 0 && (
                      <span className="rail-list__count">{matchCountByCode.get(league.code)}</span>
                    )}
                  </button>
                </li>
              )
            })}
          </ul>
        )}
      </section>

      {/* Competitions rail */}
      {competitions.data && competitions.data.length > 0 && (
        <section className="rail-card" aria-label={t.sidebar.competitions}>
          <header className="rail-card__head">
            <h3>{t.sidebar.competitions}</h3>
          </header>
          <ul className="rail-list">
            {competitions.data.map(comp => {
              const count = matchCountByCode.get(comp.code) ?? 0
              const hasLive = liveCodes.has(comp.code)
              const active = activeLeagueCode === comp.code && route.view === 'league'
              return (
                <li key={comp.code}>
                  <button
                    className={active ? 'rail-list__item rail-list__item--active' : 'rail-list__item'}
                    onClick={() => onNavigate({ view: 'league', leagueCode: comp.code })}
                  >
                    <LeagueFlag code={comp.code} />
                    <span className="rail-list__name">{comp.name}</span>
                    {hasLive && <span className="pulse rail-list__live" aria-hidden />}
                    {count > 0 && <span className="rail-list__count">{count}</span>}
                  </button>
                </li>
              )
            })}
          </ul>
        </section>
      )}
    </div>
  )
}
