import { ExpiringCache } from '../expiringCache'
import type { FeedItem } from './feed'

export interface LoadedFeed {
  /** What was asked for, so a result is never shown for a different set of favourites. */
  key: string
  feed: FeedItem[]
  /** Names of the favourites whose matches could not be loaded. */
  failed: string[]
}

/**
 * A feed stays fresh this long, so Back from a match shows it at once. A few are kept, for somebody who stars and
 * unstars a team; each can be some hundred matches.
 */
export const feedCache = new ExpiringCache<LoadedFeed>(4, 2 * 60_000)

/** Signed out: the matches are nobody's secret, but which teams they were loaded for is. */
export const clearFavoriteFeeds = () => feedCache.clear()
