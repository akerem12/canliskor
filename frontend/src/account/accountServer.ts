import type { AccountChange, AccountPreferences } from './accountData'
import type { AccountServer } from './accountStore'
import { changeAccount, getBootstrap } from './api'

const path = (...parts: string[]) => `/api/me/${parts.map(encodeURIComponent).join('/')}`

/** Which request makes which change. */
async function apply(change: AccountChange, version: number): Promise<AccountPreferences | null> {
  switch (change.kind) {
    case 'team': {
      const to = path('favorites', 'teams', change.team.teamId)
      await (change.on ? changeAccount('PUT', to, { leagueCode: change.team.leagueCode }) : changeAccount('DELETE', to))
      return null
    }
    case 'league':
      await changeAccount(change.on ? 'PUT' : 'DELETE', path('favorites', 'leagues', change.league.code))
      return null
    case 'player': {
      const { player, on } = change
      const to = path('favorites', 'players', player.playerId)
      await (on ? changeAccount('PUT', to, { leagueCode: player.leagueCode, alerts: player.alerts, muted: player.muted }) : changeAccount('DELETE', to))
      return null
    }
    case 'match': {
      const { match, preference } = change
      const to = path('matches', match.id, 'preference')
      await (preference
        ? changeAccount('PUT', to, { leagueCode: match.leagueCode, kickoff: match.kickoff, preference })
        : changeAccount('DELETE', to))
      return null
    }
    case 'preferences':
      return (await (await changeAccount('PATCH', path('preferences'), { ...change.set, version })).json()) as AccountPreferences
  }
}

export const accountServer: AccountServer = { load: getBootstrap, apply }
