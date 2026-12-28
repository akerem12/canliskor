import { useEffect, useState } from 'react'
import { getPlayers } from '../api/http'
import type { PlayersAnswer, PlayerSummary } from '../api/types'
import { ExpiringCache } from '../expiringCache'
import { localizeNames } from '../i18n/names'
import { useI18n } from '../i18n/useI18n'
import type { FavoritePlayer } from './followedPlayers'
import { MaxPlayers } from './followedPlayers'

/** As many as the server looks up at once. */
const AtOnce = 10

type Wanted = Pick<FavoritePlayer, 'playerId' | 'leagueCode'>
type Ask = (players: Wanted[], signal: AbortSignal) => Promise<PlayersAnswer>

/** Transfers are rare: a page left open asks again about a player after an hour. */
const known = new ExpiringCache<PlayerSummary>(MaxPlayers * 2, 60 * 60_000)
/** Whether there are ratings at all may be switched at any time. */
const ratings = new ExpiringCache<boolean>(1, 5 * 60_000)

/**
 * Asks about whoever isn't known yet, a few at a time and one request after the other: a long list must not keep the
 * server from answering anybody else. What has arrived is told after each.
 */
export async function loadPlayers(players: readonly Wanted[], signal: AbortSignal, onNews: () => void, ask: Ask = getPlayers) {
  const missing = players.filter(({ playerId }) => !known.get(playerId))
  if (missing.length === 0 && ratings.get('') !== undefined) return
  for (let from = 0; from === 0 || from < missing.length; from += AtOnce) {
    const answer = await ask(missing.slice(from, from + AtOnce).map(({ playerId, leagueCode }) => ({ playerId, leagueCode })), signal)
    if (signal.aborted) return
    for (const player of answer.players) known.set(player.playerId, player)
    ratings.set('', answer.ratings)
    onNews()
  }
}

/** For tests: as if the page had just been loaded. */
export function forgetPlayers() {
  known.clear()
  ratings.clear()
}

export interface PlayerDetails {
  /** Who they are and play for now. Without an entry it isn't known (yet). */
  of: (playerId: string) => PlayerSummary | undefined
  /** Null until it is known. */
  hasRatings: boolean | null
  /** Somebody's club couldn't be asked for. */
  failed: boolean
  retry: () => void
}

/**
 * The present clubs of these players, and whether there are ratings. Without players it only asks about the latter.
 * @param isWanted While this is false nothing is asked.
 */
export function usePlayerDetails(players: readonly Wanted[], isWanted = true): PlayerDetails {
  const { language } = useI18n()
  const [, setNews] = useState(0)
  const [attempt, setAttempt] = useState(0)
  const [failed, setFailed] = useState(false)
  const key = players.map(({ leagueCode, playerId }) => `${leagueCode}/${playerId}`).join()

  useEffect(() => {
    if (!isWanted) return
    const controller = new AbortController()
    loadPlayers(players, controller.signal, () => setNews(n => n + 1)).then(
      () => setFailed(false),
      () => {
        if (!controller.signal.aborted) setFailed(true)
      },
    )
    return () => controller.abort()
    // `key` stands for the players: what is wanted of them is no reason to ask again.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, attempt, isWanted])

  return {
    of: playerId => localizeNames(known.get(playerId), language),
    hasRatings: ratings.get('') ?? null,
    failed: failed && players.some(({ playerId }) => !known.get(playerId)),
    retry: () => setAttempt(n => n + 1),
  }
}
