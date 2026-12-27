import { getCompetitions } from '../api/http'
import type { LeagueMatches } from '../api/types'
import { useFetch } from '../api/useFetch'
import { useFavorites } from '../favorites/useFavorites'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { LeagueLogo, Skeleton, TeamLogo } from './common'
import { ChevronRightIcon, PlusIcon, StarIcon } from './Icons'

/** How many leagues are listed; the page behind "All leagues" has every one. */
const ShownLeagues = 8

interface Props {
  leagues: LeagueMatches[]
  route: Route
  onSearch: () => void
  onNavigate: (route: Route) => void
}

/** The leagues, with how many matches each has on the chosen day, and the visitor's own teams. */
export function LeftSidebar({ leagues, route, onSearch, onNavigate }: Props) {
  const { t } = useI18n()
  const { favorites } = useFavorites()
  const competitions = useFetch('competitions', getCompetitions)

  const matchCount = new Map(leagues.map(league => [league.code, league.matches.length]))
  const favoriteCodes = new Set(favorites.leagues.map(league => league.code))
  // The favourites first, then those that play; otherwise in the order they always have.
  const rankOf = (code: string) => (favoriteCodes.has(code) ? 0 : matchCount.has(code) ? 1 : 2)
  const shown = [...competitions.data ?? []].sort((a, b) => rankOf(a.code) - rankOf(b.code)).slice(0, Math.max(ShownLeagues, favoriteCodes.size))
  const itemClass = (active: boolean) => (active ? 'rail-list__item rail-list__item--active' : 'rail-list__item')

  return (
    <div className="rail">
      <section className="rail-card" aria-label={t.sidebar.leagues}>
        <header className="rail-card__head"><h2>{t.sidebar.leagues}</h2></header>
        {competitions.loading && <div className="rail-card__body"><Skeleton rows={ShownLeagues} height={30} /></div>}
        <ul className="rail-list">
          {shown.map(({ code, name }) => {
            const active = route.view === 'league' && route.leagueCode === code
            const count = matchCount.get(code) ?? 0
            return (
              <li key={code}>
                <button className={itemClass(active)} aria-current={active ? 'page' : undefined} onClick={() => onNavigate({ view: 'league', leagueCode: code })}>
                  <LeagueLogo code={code} size={20} />
                  <span className="rail-list__name">{name}</span>
                  {favoriteCodes.has(code) && <StarIcon filled size={13} className="rail-list__star" />}
                  {count > 0 && <span className="rail-list__count" title={t.sidebar.matchCount(count)}>{count}<span className="visually-hidden"> {t.sidebar.matchUnit}</span></span>}
                </button>
              </li>
            )
          })}
        </ul>
        <button className="card-foot card-foot--quiet" onClick={() => onNavigate({ view: 'leagues' })}>{t.leagues.all} <ChevronRightIcon size={16} /></button>
      </section>

      <section className="rail-card" aria-label={t.sidebar.myTeams}>
        <header className="rail-card__head">
          <h2>{t.sidebar.myTeams}</h2>
          <button className="iconbutton iconbutton--small" aria-label={t.sidebar.addTeam} title={t.sidebar.addTeam} onClick={onSearch}><PlusIcon size={18} /></button>
        </header>
        {favorites.teams.length === 0
          ? <p className="rail-card__empty">{t.sidebar.noTeams}</p>
          : (
            <ul className="rail-list">
              {favorites.teams.map(({ teamId, leagueCode, name, logoUrl }) => {
                const active = route.view === 'team' && route.teamId === teamId
                return (
                  <li key={teamId}>
                    <button className={itemClass(active)} aria-current={active ? 'page' : undefined} onClick={() => onNavigate({ view: 'team', leagueCode, teamId })}>
                      <TeamLogo team={{ id: teamId, name, shortName: name, logoUrl }} size={22} />
                      <span className="rail-list__name">{name}</span>
                      <ChevronRightIcon size={15} className="rail-list__more" />
                    </button>
                  </li>
                )
              })}
            </ul>
          )}
        {(favorites.teams.length > 0 || favorites.leagues.length > 0) && (
          <button className="card-foot card-foot--quiet" onClick={() => onNavigate({ view: 'favorites' })}>{t.sidebar.edit}</button>
        )}
      </section>
    </div>
  )
}
