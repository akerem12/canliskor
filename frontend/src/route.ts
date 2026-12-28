// Which page is open, kept in the URL's query string so every page can be linked to and Back works.

export type Route =
  | { view: 'matches' }
  | { view: 'leagues' }
  | { view: 'favorites'; tab?: 'matches' | 'players' | 'history' }
  | { view: 'league'; leagueCode: string }
  | { view: 'team'; leagueCode: string; teamId: string }
  | { view: 'match'; leagueCode: string; matchId: string }
  /** Without a season: the latest one. The tab is only given when the page should open on it. */
  | { view: 'f1'; season?: number; tab?: string }
  | { view: 'f1-race'; season: number; round: number }
  | { view: 'f1-driver'; id: string }
  | { view: 'f1-team'; id: string }
  /** Without a page: one's own account, or for a guest signing in. */
  | { view: 'account'; page?: AccountPageName }
  | { view: 'privacy' }

export const favoritesTabs = ['matches', 'players', 'history'] as const

const accountPages = ['register', 'forgot', 'reset', 'verify'] as const
export type AccountPageName = (typeof accountPages)[number]

/**
 * "?league=tur.1&match=401888379" → that match; "?league=tur.1&team=1895" → that team; "?league=tur.1" → the
 * league's table; "?view=f1&season=2024&race=5" → that Formula 1 race, without a race the season; "?view=f1&driver=hamilton"
 * and "?view=f1&team=ferrari" → their profiles; "?view=account&page=register" → a page about one's account; "?view=leagues" → the list of leagues; "?view=favorites" → the favourites; anything else → the matches of the day.
 */
export function routeFromSearch(search: string): Route {
  const params = new URLSearchParams(search)
  const leagueCode = params.get('league')
  const matchId = params.get('match')
  const teamId = params.get('team')

  if (leagueCode && matchId) return { view: 'match', leagueCode, matchId }
  if (leagueCode && teamId) return { view: 'team', leagueCode, teamId }
  if (leagueCode) return { view: 'league', leagueCode }
  if (params.get('view') === 'leagues') return { view: 'leagues' }
  if (params.get('view') === 'favorites') {
    const tab = favoritesTabs.find(name => name === params.get('tab'))
    return { view: 'favorites', ...(tab && { tab }) }
  }
  if (params.get('view') === 'privacy') return { view: 'privacy' }
  if (params.get('view') === 'account') {
    const page = accountPages.find(name => name === params.get('page'))
    return { view: 'account', ...(page && { page }) }
  }
  if (params.get('view') === 'f1') {
    const season = numberParam(params, 'season', /^\d{4}$/)
    const round = numberParam(params, 'race', /^\d{1,2}$/)
    if (season && round) return { view: 'f1-race', season, round }
    const driver = params.get('driver')
    if (driver) return { view: 'f1-driver', id: driver }
    const team = params.get('team')
    if (team) return { view: 'f1-team', id: team }
    const tab = params.get('tab')
    return { view: 'f1', ...(season && { season }), ...(tab && { tab }) }
  }
  return { view: 'matches' }
}

function numberParam(params: URLSearchParams, name: string, shape: RegExp): number | undefined {
  const value = params.get(name)
  return value && shape.test(value) ? Number(value) : undefined
}

/**
 * The query string for a route. Only the selected day (?date=) survives from the current one, so returning to the
 * matches shows the same day; a match's open tab and the like belong to the page being left.
 */
export function routeToSearch(route: Route, currentSearch: string): string {
  const params = new URLSearchParams()
  const date = new URLSearchParams(currentSearch).get('date')
  if (date) params.set('date', date)

  switch (route.view) {
    case 'leagues':
      params.set('view', 'leagues')
      break
    case 'favorites':
      params.set('view', 'favorites')
      if (route.tab) params.set('tab', route.tab)
      break
    case 'f1':
      params.set('view', 'f1')
      if (route.season) params.set('season', String(route.season))
      if (route.tab) params.set('tab', route.tab)
      break
    case 'f1-race':
      params.set('view', 'f1')
      params.set('season', String(route.season))
      params.set('race', String(route.round))
      break
    case 'f1-driver':
      params.set('view', 'f1')
      params.set('driver', route.id)
      break
    case 'f1-team':
      params.set('view', 'f1')
      params.set('team', route.id)
      break
    case 'account':
      params.set('view', 'account')
      if (route.page) params.set('page', route.page)
      break
    case 'privacy':
      params.set('view', 'privacy')
      break
    case 'league':
      params.set('league', route.leagueCode)
      break
    case 'team':
      params.set('league', route.leagueCode)
      params.set('team', route.teamId)
      break
    case 'match':
      params.set('league', route.leagueCode)
      params.set('match', route.matchId)
      break
  }

  const search = params.toString()
  return search ? `?${search}` : ''
}

export const sameRoute = (a: Route, b: Route) => JSON.stringify(a) === JSON.stringify(b)
