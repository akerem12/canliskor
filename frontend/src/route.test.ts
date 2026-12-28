import { describe, expect, it } from 'vitest'
import type { Route } from './route'
import { routeFromSearch, routeToSearch, sameRoute } from './route'

describe('routeFromSearch', () => {
  it('opens the matches of the day by default', () => {
    expect(routeFromSearch('')).toEqual({ view: 'matches' })
    expect(routeFromSearch('?date=2026-10-10')).toEqual({ view: 'matches' })
    expect(routeFromSearch('?match=1')).toEqual({ view: 'matches' })
  })

  it('reads a match, a team, a league and the league list', () => {
    expect(routeFromSearch('?league=tur.1&match=401')).toEqual({ view: 'match', leagueCode: 'tur.1', matchId: '401' })
    expect(routeFromSearch('?league=tur.1&team=1895')).toEqual({ view: 'team', leagueCode: 'tur.1', teamId: '1895' })
    expect(routeFromSearch('?league=tur.1')).toEqual({ view: 'league', leagueCode: 'tur.1' })
    expect(routeFromSearch('?view=leagues')).toEqual({ view: 'leagues' })
    expect(routeFromSearch('?view=favorites')).toEqual({ view: 'favorites' })
  })

  it('opens a tab of the favourites, and the page itself for one that does not exist', () => {
    expect(routeFromSearch('?view=favorites&tab=players')).toEqual({ view: 'favorites', tab: 'players' })
    expect(routeFromSearch('?view=favorites&tab=squads')).toEqual({ view: 'favorites' })
  })

  it('reads a Formula 1 season and race', () => {
    expect(routeFromSearch('?view=f1')).toEqual({ view: 'f1' })
    expect(routeFromSearch('?view=f1&season=1988&tab=drivers')).toEqual({ view: 'f1', season: 1988, tab: 'drivers' })
    expect(routeFromSearch('?view=f1&driver=hamilton')).toEqual({ view: 'f1-driver', id: 'hamilton' })
    expect(routeFromSearch('?view=f1&team=ferrari')).toEqual({ view: 'f1-team', id: 'ferrari' })
    expect(routeFromSearch('?view=f1&season=2026&race=5')).toEqual({ view: 'f1-race', season: 2026, round: 5 })
  })

  it('ignores a season or race that is no number', () => {
    expect(routeFromSearch('?view=f1&season=last')).toEqual({ view: 'f1' })
    expect(routeFromSearch('?view=f1&season=2026&race=x')).toEqual({ view: 'f1', season: 2026 })
    expect(routeFromSearch('?view=f1&race=5')).toEqual({ view: 'f1' })
  })

  it('still opens links to a match tab', () => {
    expect(routeFromSearch('?league=tur.1&match=401&tab=squads')).toEqual({ view: 'match', leagueCode: 'tur.1', matchId: '401' })
  })
})

describe('routeToSearch', () => {
  const routes: Route[] = [
    { view: 'matches' },
    { view: 'leagues' },
    { view: 'favorites' },
    { view: 'favorites', tab: 'history' },
    { view: 'league', leagueCode: 'bra.1' },
    { view: 'team', leagueCode: 'bra.1', teamId: '2026' },
    { view: 'match', leagueCode: 'bra.1', matchId: '401' },
    { view: 'f1' },
    { view: 'f1', season: 1950, tab: 'constructors' },
    { view: 'f1-race', season: 2026, round: 23 },
    { view: 'f1-driver', id: 'max_verstappen' },
    { view: 'f1-team', id: 'lotus-climax' },
  ]

  it('round-trips every route', () => {
    for (const route of routes) {
      expect(routeFromSearch(routeToSearch(route, ''))).toEqual(route)
    }
  })

  it('keeps the selected day and drops everything else', () => {
    expect(routeToSearch({ view: 'matches' }, '?date=2026-10-10&league=tur.1&match=1&tab=squads')).toBe('?date=2026-10-10')
    expect(routeToSearch({ view: 'team', leagueCode: 'tur.1', teamId: '1895' }, '?date=2026-10-10'))
      .toBe('?date=2026-10-10&league=tur.1&team=1895')
  })

  it('is empty for the plain matches page', () => {
    expect(routeToSearch({ view: 'matches' }, '?view=leagues')).toBe('')
  })
})

describe('sameRoute', () => {
  it('compares by value', () => {
    expect(sameRoute({ view: 'league', leagueCode: 'tur.1' }, { view: 'league', leagueCode: 'tur.1' })).toBe(true)
    expect(sameRoute({ view: 'league', leagueCode: 'tur.1' }, { view: 'league', leagueCode: 'eng.1' })).toBe(false)
  })

  it('opens the pages about an account, and only those there are', () => {
    expect(routeFromSearch('?view=account')).toEqual({ view: 'account' })
    expect(routeFromSearch('?view=account&page=verify')).toEqual({ view: 'account', page: 'verify' })
    expect(routeFromSearch('?view=account&page=anything')).toEqual({ view: 'account' })
    expect(routeFromSearch('?view=privacy')).toEqual({ view: 'privacy' })
    expect(routeToSearch({ view: 'account', page: 'reset' }, '')).toBe('?view=account&page=reset')
    expect(routeToSearch({ view: 'privacy' }, '')).toBe('?view=privacy')
  })
})
