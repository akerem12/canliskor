// Every page but the first. Whoever only looks at the scores doesn't have to download the others.

import { lazyPage } from './lazyPage'
import { loadPlayerDialog } from './players/loadPlayerDialog'
import { QuickMatchPanel } from './quick/QuickMatchPanel'
import type { Route } from './route'

const f1 = () => import('./f1/pages')
const leagues = () => import('./components/LeaguePages')

export const MatchPage = lazyPage(() => import('./components/MatchPage').then(file => file.MatchPage))
export const TeamPage = lazyPage(() => import('./components/TeamPage').then(file => file.TeamPage))
export const LeaguePage = lazyPage(() => leagues().then(file => file.LeaguePage))
export const LeaguesPage = lazyPage(() => leagues().then(file => file.LeaguesPage))
export const FavoritesPage = lazyPage(() => import('./favorites/FavoritesPage').then(file => file.FavoritesPage))
export const F1Page = lazyPage(() => f1().then(file => file.F1Page))
export const F1RacePage = lazyPage(() => f1().then(file => file.F1RacePage))
export const F1DriverPage = lazyPage(() => f1().then(file => file.F1DriverPage))
export const F1TeamPage = lazyPage(() => f1().then(file => file.F1TeamPage))
export const AccountPage = lazyPage(() => import('./account/AccountPage').then(file => file.AccountPage))
export const PrivacyPage = lazyPage(() => import('./account/PrivacyPage').then(file => file.PrivacyPage))

const pageOf: Partial<Record<Route['view'], { preload: () => void }>> = {
  match: MatchPage, team: TeamPage, league: LeaguePage, leagues: LeaguesPage, favorites: FavoritesPage,
  f1: F1Page, 'f1-race': F1RacePage, 'f1-driver': F1DriverPage, 'f1-team': F1TeamPage,
  account: AccountPage, privacy: PrivacyPage,
}

/** For a page that is about to be drawn: fetching starts at once instead of after the first drawing. */
export const preloadPage = (route: Route) => pageOf[route.view]?.preload()

/** The pages of football, which most visitors go to next. Called when the scores are there and nothing else is waiting. */
export function preloadFootball() {
  for (const page of [QuickMatchPanel, MatchPage, LeaguePage, TeamPage, FavoritesPage]) page.preload()
  void loadPlayerDialog().catch(() => {})
}
