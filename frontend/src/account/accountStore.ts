// One account's data while somebody is signed in: held in memory only, the server has the lasting copy.
//
// A click shows at once. What the server has confirmed and what is still on its way are kept apart, and the page shows
// the one on top of the other. So undoing a change that failed is leaving it out, whatever else happened meanwhile.
//
// Requests go one after another: "on" and "off" can't overtake each other, and an answer that was read before a change
// can't wipe it out.

import type { AccountChange, AccountData, AccountPreferences, Bootstrap } from './accountData'
import { applyChange, fromBootstrap, nothingYet } from './accountData'
import { AccountError } from './api'

export interface AccountServer {
  load: () => Promise<Bootstrap>
  /**
   * @param version Of the preferences the change is based on.
   * @returns The preferences as they are now, if those were changed.
   */
  apply: (change: AccountChange, version: number) => Promise<AccountPreferences | null>
}

export interface AccountSnapshot {
  /** Null until it has been loaded once. */
  data: AccountData | null
  /** It couldn't be loaded, and there is nothing to show. */
  failed: boolean
  /** The code of what kept the last change from being saved; it has been undone. */
  problem: string | null
}

export const emptySnapshot: AccountSnapshot = { data: null, failed: false, problem: null }

const codeOf = (error: unknown) => (error instanceof AccountError ? error.code : 'unexpected')

export class AccountStore {
  private readonly server: AccountServer
  private readonly listeners = new Set<() => void>()
  private snapshot = emptySnapshot
  private confirmed: AccountData | null = null
  private pending: AccountChange[] = []
  private queue: Promise<void> = Promise.resolve()
  private waitingRefresh: Promise<void> | null = null
  private loadedAt = 0
  private closed = false

  constructor(server: AccountServer) {
    this.server = server
  }

  readonly subscribe = (listener: () => void) => {
    this.listeners.add(listener)
    return () => {
      this.listeners.delete(listener)
    }
  }

  readonly getSnapshot = () => this.snapshot

  open() {
    this.closed = false
    void this.refresh()
  }

  /** Signed out, or somebody else signed in: whatever is still waiting must not reach the next account. */
  close() {
    this.closed = true
    this.confirmed = null
    this.pending = []
    this.waitingRefresh = null
    this.snapshot = emptySnapshot
  }

  /** Asks the server for everything again. One that is waiting for its turn serves whoever asks meanwhile. */
  refresh(): Promise<void> {
    this.waitingRefresh ??= this.enqueue(async () => {
      this.waitingRefresh = null
      try {
        await this.load()
        this.show({ failed: false })
      } catch {
        // What was there stays; without anything the page says so and tries again.
        this.show({ failed: this.confirmed === null })
      }
    })
    return this.waitingRefresh
  }

  refreshIfOlderThan(ms: number) {
    if (Date.now() - this.loadedAt >= ms) void this.refresh()
  }

  change(change: AccountChange): Promise<void> {
    this.pending = [...this.pending, change]
    this.show({ problem: null })
    return this.enqueue(async () => {
      let problem: string | null = null
      try {
        await this.send(change)
      } catch (error) {
        problem = codeOf(error)
      }
      this.pending = this.pending.filter(waiting => waiting !== change)
      this.show(problem === null ? {} : { problem })
    })
  }

  dismissProblem() {
    this.show({ problem: null })
  }

  /** Once everything asked for so far has been answered. */
  settled(): Promise<void> {
    return this.queue
  }

  private enqueue(run: () => Promise<void>): Promise<void> {
    this.queue = this.queue.then(() => (this.closed ? undefined : run()))
    return this.queue
  }

  private async load() {
    const answer = await this.server.load()
    if (this.closed) return
    this.confirmed = fromBootstrap(answer, this.confirmed)
    this.loadedAt = Date.now()
  }

  private async send(change: AccountChange) {
    let preferences: AccountPreferences | null
    try {
      preferences = await this.server.apply(change, this.confirmed?.preferences.version ?? 0)
    } catch (error) {
      if (codeOf(error) !== 'changed_elsewhere') throw error
      // Another device was first. With what it chose in place, this one's wish is a new change on top of it.
      await this.load()
      // Closed meanwhile: whoever is signed in now, it isn't their wish.
      if (this.closed) return
      preferences = await this.server.apply(change, this.confirmed?.preferences.version ?? 0)
    }

    if (this.closed) return
    if (this.confirmed === null) await this.load()
    else {
      const after = applyChange(this.confirmed, change)
      this.confirmed = preferences ? { ...after, preferences } : after
    }
  }

  private show(news: Partial<Pick<AccountSnapshot, 'failed' | 'problem'>>) {
    if (this.closed) return
    const base = this.confirmed ?? (this.pending.length > 0 ? nothingYet : null)
    this.snapshot = { ...this.snapshot, ...news, data: base && this.pending.reduce(applyChange, base) }
    for (const listener of this.listeners) listener()
  }
}
