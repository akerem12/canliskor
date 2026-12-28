import { beforeEach, describe, expect, it } from 'vitest'
import type { PlayersAnswer } from '../api/types'
import { choose, newlyFollowed, noFavorites, parseFavorites, withoutPlayer, withPlayer } from './favorites'
import type { FavoritePlayer } from './followedPlayers'
import { allAlerts, isSilent, readAlerts, toggleAlert, toggleSilence } from './followedPlayers'
import { forgetPlayers, loadPlayers } from './usePlayerDetails'

const club = { id: '432', name: 'Galatasaray', shortName: 'GS', logoUrl: null }
const icardi: FavoritePlayer = { playerId: '9', leagueCode: 'tur.1', name: 'Icardi', team: club, alerts: ['goal'], muted: false }
const other: FavoritePlayer = { ...icardi, playerId: '10', name: 'Torreira' }

describe('the players somebody follows', () => {
  it('are followed with everything there is to hear about them', () => {
    const player = newlyFollowed(icardi)
    expect(player.alerts).toEqual(['start', 'bench', 'on', 'goal', 'assist', 'card', 'off', 'rating', 'best'])
    expect(isSilent(player)).toBe(false)
  })

  it('keep their place when something else is chosen', () => {
    const both = [icardi, other]
    expect(choose({ ...noFavorites, players: both }, ['9'], { muted: true }).reduce(withPlayer, both).map(p => [p.playerId, p.muted])).toEqual([['9', true], ['10', false]])
    expect(choose({ ...noFavorites, players: both }, ['404'], { muted: true })).toEqual([])
    expect(withoutPlayer(both, '9')).toEqual([other])
  })

  it('switch single news on and off, always in the same order', () => {
    expect(toggleAlert(['goal', 'best'], 'start')).toEqual(['start', 'goal', 'best'])
    expect(toggleAlert(['goal', 'best'], 'goal')).toEqual(['best'])
  })

  it('are muted with the bell without forgetting what was chosen', () => {
    const muted = { ...icardi, ...toggleSilence(icardi) }
    expect([isSilent(muted), muted.alerts]).toEqual([true, ['goal']])
    expect({ ...muted, ...toggleSilence(muted) }).toEqual(icardi)
    // Nothing chosen at all: the bell means everything then.
    expect(toggleSilence({ alerts: [], muted: false })).toEqual({ muted: false, alerts: allAlerts })
  })
})

describe('reading them back', () => {
  const stored = (players: unknown) => parseFavorites(JSON.stringify({ teams: [], leagues: [], players })).players

  it('gives what was stored', () => {
    expect(stored([icardi, other])).toEqual([icardi, other])
  })

  it('finds none in what was stored before there were any', () => {
    expect(parseFavorites('{"teams":[],"leagues":[]}').players).toEqual([])
    expect(stored('x')).toEqual([])
  })

  it('drops what the server would refuse the whole list for', () => {
    expect(stored([null, 7, { ...icardi, playerId: 9 }, { ...icardi, playerId: "9' or 1=1" }, { ...icardi, playerId: '1234567890123456' }, { playerId: '9' }, other])).toEqual([other])
  })

  it('copes with a half damaged one', () => {
    expect(stored([{ playerId: '9', leagueCode: 'tur.1', name: 5, team: { id: '432' }, alerts: ['goal', 'goal', 'unheard-of'], muted: 'yes' }]))
      .toEqual([{ playerId: '9', leagueCode: 'tur.1', name: '', team: null, alerts: ['goal'], muted: false }])
    expect(readAlerts(undefined)).toEqual(allAlerts)
    expect(readAlerts([])).toEqual([])
  })
})

describe('asking who they play for now', () => {
  let asked: string[][]
  const answer = (ids: string[], ratings = true): PlayersAnswer =>
    ({ players: ids.map(playerId => ({ playerId, name: `N${playerId}`, jersey: null, position: null, team: club })), ratings })
  const ask = async (players: { playerId: string }[]) => {
    asked.push(players.map(p => p.playerId))
    return answer(asked.at(-1)!)
  }
  const many = (count: number) => Array.from({ length: count }, (_, i) => ({ playerId: `${i + 1}`, leagueCode: 'tur.1' }))
  const signal = () => new AbortController().signal
  beforeEach(() => {
    asked = []
    forgetPlayers()
  })

  it('goes ten at a time, and not twice for the same player', async () => {
    let news = 0
    await loadPlayers(many(23), signal(), () => news++, ask)
    expect(asked.map(ids => ids.length)).toEqual([10, 10, 3])
    expect(news).toBe(3)

    await loadPlayers([...many(23), { playerId: '99', leagueCode: 'eng.1' }], signal(), () => {}, ask)
    expect(asked.slice(3)).toEqual([['99']])
  })

  it('asks once without a player whether there are ratings', async () => {
    await loadPlayers([], signal(), () => {}, ask)
    await loadPlayers([], signal(), () => {}, ask)
    expect(asked).toEqual([[]])
  })

  it('keeps what has arrived when the rest does not', async () => {
    const failing = async (players: { playerId: string }[]) => {
      if (asked.length === 1) throw new Error('offline')
      return ask(players)
    }
    await expect(loadPlayers(many(15), signal(), () => {}, failing)).rejects.toThrow('offline')
    await loadPlayers(many(15), signal(), () => {}, ask)
    expect(asked.map(ids => ids.length)).toEqual([10, 5])
  })

  it('stops for somebody who has left the page', async () => {
    const controller = new AbortController()
    let news = 0
    await loadPlayers(many(15), controller.signal, () => news++, async players => {
      controller.abort()
      return ask(players)
    })
    expect([asked.length, news]).toEqual([1, 0])
  })
})
