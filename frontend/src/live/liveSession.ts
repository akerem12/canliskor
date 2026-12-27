import { isAbortError } from '../api/http'
import type { LeagueMatches, Match, MatchDay, MatchDetail, MatchListChangedMessage, MatchUpdatedMessage } from '../api/types'
import { isInPlay } from '../api/types'
import { ExpiringCache } from '../expiringCache'
import { addDays, istanbulHour, istanbulToday } from '../time'
import type { LoadedDay, ScoresAction, ScoresState } from './matchState'
import { initialState, looksDifferent, mergeLeagues, scoresReducer } from './matchState'

// What keeps the scores of an open page current, without React so it can be tested with a clock of its own:
//
//  1. The day is asked for over REST at once; nobody waits for the live connection to see the matches.
//  2. Beside it the live connection is made. Once the server knows what to send, the day is asked for again, so nothing
//     that happened in between is missed. The same after every reconnect.
//  3. Without a live connection the day is asked for every few seconds instead: less often while nothing is in play or
//     the server doesn't answer, and not at all while nobody is looking.

/** What is needed of SignalR's HubConnection. */
export interface LiveConnection {
  readonly connectionId: string | null
  start(): Promise<void>
  stop(): Promise<void>
  invoke(method: string, ...args: unknown[]): Promise<unknown>
  on(method: string, handler: (...args: never[]) => void): void
  onclose(callback: () => void): void
}

export interface LiveServer {
  getDay(date: string | undefined, signal: AbortSignal): Promise<MatchDay>
  getLive(signal: AbortSignal): Promise<LeagueMatches[]>
  getLeagues(): Promise<string[]>
  /** A new connection, not started yet. */
  connect(): Promise<LiveConnection>
}

/**
 * "polling": the page can't get a live connection, but it can get the scores, and does so regularly.
 * "offline": it can't get either.
 */
export type ConnectionStatus = 'connecting' | 'live' | 'reconnecting' | 'polling' | 'offline'

/** Whether what is on the page may be behind what happens on the pitch. */
export const isStale = (status: ConnectionStatus) => status === 'reconnecting' || status === 'offline'

export interface LiveSessionEvents {
  /** Only called if there is something else to show. */
  scores(state: ScoresState): void
  /** @param previous The match as it was known before, on whichever day; undefined if it wasn't. */
  updated(message: MatchUpdatedMessage, previous: Match | undefined): void
  status(status: ConnectionStatus): void
  /** The day being shown. */
  date(date: string): void
  /** Why the last request failed; null after one that didn't. */
  error(error: unknown): void
  /** The live connection's id, null while there is none. */
  connection(id: string | null): void
  accountChanged(): void
}

export interface WatchedMatch {
  leagueCode: string
  matchId: string
  onDetail: (detail: MatchDetail) => void
  /** Something may have been missed: the match should be asked for again. */
  onMissed: () => void
}

const FirstRetryMs = 1_000
const LongestRetryMs = 30_000
/** Without a live connection: while a match is in play, and otherwise. */
const PollMs = { inPlay: 15_000, quiet: 60_000 }
/** A server that has just started gets its leagues within seconds; one it can't get it tries again every minute. */
const RecheckMs = { Loading: 3_000, Partial: 60_000 }
/** Several leagues' lists change together, above all after a start. They are fetched once, and not by every page at once. */
const ListSettleMs = 1_000
const DayCheckMs = 60_000
/** Nobody has looked for this long: the connection only costs the phone's battery and the server's memory. */
const SleepAfterHiddenMs = 5 * 60_000
/** Hidden for longer than this, a phone may have cut the connection without telling. */
const DoubtAfterHiddenMs = 30_000
const CheckTimeoutMs = 5_000
/** Until then a match of the day before may still be in play; the server's list of today doesn't have it. */
const YesterdayIsOverAtHour = 6

/** Somewhere between three quarters and all of it: pages that lost the server together don't come back together. */
const spread = (ms: number) => ms * (0.75 + Math.random() / 4)

const backoff = (failures: number, longestMs = LongestRetryMs) => Math.min(FirstRetryMs * 2 ** failures, longestMs)

export class LiveSession {
  private readonly server: LiveServer
  private readonly events: LiveSessionEvents
  /** True if notifications come from this page itself, so it has to stay connected while hidden. */
  private readonly isNeededHidden: () => boolean
  private readonly maxDaysAway: number

  private offset: number
  private isDisposed = false
  /** False while the app is in the background or the page was hidden for long: no connection and no requests. */
  private isAwake = true
  private isVisible = true
  private hiddenAt = 0

  private connection: LiveConnection | null = null
  private isLive = false
  private wasLive = false
  private connectFailures = 0
  /** Counts the attempts, so one that was given up can tell. */
  private attempt = 0
  private leagues: string[] | null = null
  private watched: WatchedMatch | null = null

  private state = initialState
  private asked = 0
  private shown = 0
  private loadFailures = 0
  private current: (LoadedDay & { date: string }) | null = null
  private dayLoads = new AbortController()
  /** Only for showing a day at once; whatever is shown is loaded again straight after. */
  private readonly days = new ExpiringCache<LoadedDay>(7, 15 * 60_000)
  private readonly daysAhead = new Set<string>()
  /** Every match seen lately, to compare an update with. Two days of all leagues are some 400. */
  private readonly known = new ExpiringCache<Match>(1_000, 24 * 60 * 60_000)

  private readonly timers: Partial<Record<'start' | 'connect' | 'poll' | 'list' | 'sleep', ReturnType<typeof setTimeout>>> = {}
  private dayTimer: ReturnType<typeof setInterval> | undefined

  constructor(server: LiveServer, events: LiveSessionEvents, options: { offset: number; maxDaysAway: number; isNeededHidden: () => boolean }) {
    this.server = server
    this.events = events
    this.offset = options.offset
    this.maxDaysAway = options.maxDaysAway
    this.isNeededHidden = options.isNeededHidden
  }

  start() {
    // Deferred: React StrictMode (dev) mounts, unmounts and remounts at once.
    this.later('start', 0, () => {
      void this.load()
      void this.connect()
    })
    // At Istanbul midnight every relative day moves on: today becomes yesterday.
    this.dayTimer = setInterval(() => {
      if (this.isAwake && this.isVisible && this.current && this.current.date !== this.day()) void this.load()
    }, DayCheckMs)
  }

  dispose() {
    this.isDisposed = true
    this.stopEverything()
    clearInterval(this.dayTimer)
    this.dayLoads.abort()
  }

  /** @param offset Days from today. */
  show(offset: number) {
    if (offset === this.offset) return
    this.offset = offset
    // Whatever is on its way is for a day nobody looks at any more.
    this.dayLoads.abort()
    this.dayLoads = new AbortController()
    void this.load()
  }

  /** Doesn't wait any longer, but tries everything again now. */
  retry() {
    if (this.isDisposed || !this.isAwake) return
    this.loadFailures = 0
    this.connectFailures = 0
    void this.load(this.current !== null)
    if (!this.isLive) void this.connect()
  }

  /** The Android app went to the background (false) or came back. */
  setActive(isActive: boolean) {
    if (isActive) this.wake()
    else this.sleep()
  }

  setVisible(isVisible: boolean) {
    if (this.isDisposed || isVisible === this.isVisible) return
    this.isVisible = isVisible
    if (!isVisible) {
      this.hiddenAt = Date.now()
      this.stop('poll')
      if (!this.isNeededHidden()) this.later('sleep', SleepAfterHiddenMs, () => this.sleep())
      return
    }

    this.stop('sleep')
    if (!this.isAwake) this.wake()
    else if (Date.now() - this.hiddenAt > DoubtAfterHiddenMs) this.resume()
    else this.planNextLoad()
  }

  /** The device has a network again. */
  backOnline() {
    if (!this.isDisposed && this.isAwake) this.resume()
  }

  /** This match's page is open: the server sends its detail while it is in play. */
  watch(match: WatchedMatch) {
    this.watched = match
    // Not connected yet: connect() does it.
    if (this.isLive) this.connection?.invoke('SubscribeToMatch', match.leagueCode, match.matchId).catch(() => {})
  }

  unwatch(match: WatchedMatch) {
    if (this.watched === match) this.watched = null
    if (this.isLive) this.connection?.invoke('UnsubscribeFromMatch', match.leagueCode, match.matchId).catch(() => {})
  }

  private wake() {
    if (this.isDisposed || this.isAwake) return
    this.isAwake = true
    this.hiddenAt = Date.now()
    this.loadFailures = 0
    this.connectFailures = 0
    void this.load(this.current?.date === this.day())
    void this.connect()
  }

  private sleep() {
    if (this.isDisposed || !this.isAwake) return
    this.isAwake = false
    this.stopEverything()
  }

  private stopEverything() {
    this.attempt++
    this.disconnect()
    for (const name of Object.keys(this.timers) as (keyof typeof this.timers)[]) this.stop(name)
  }

  /** Back after a while: the scores first, then the connection, which may be dead without knowing it. */
  private resume() {
    this.loadFailures = 0
    this.connectFailures = 0
    void this.load(this.current?.date === this.day())
    this.watched?.onMissed()
    if (this.isLive) void this.check()
    else void this.connect()
  }

  private async check() {
    const connection = this.connection
    if (!connection) return
    let timer: ReturnType<typeof setTimeout> | undefined
    try {
      await Promise.race([
        connection.invoke('SubscribeToLeagues', this.leagues ?? []),
        new Promise((_, reject) => {
          timer = setTimeout(() => reject(new Error('The live connection does not answer')), CheckTimeoutMs)
        }),
      ])
    } catch {
      if (this.connection === connection && !this.isDisposed && this.isAwake) void this.connect()
    } finally {
      clearTimeout(timer)
    }
  }

  private async connect() {
    if (this.isDisposed || !this.isAwake) return
    this.stop('connect')
    this.disconnect()
    const mine = ++this.attempt
    const isGivenUp = () => mine !== this.attempt
    this.tellStatus()

    let connection: LiveConnection | null = null
    try {
      connection = await this.server.connect()
      if (isGivenUp()) return
      this.connection = connection
      this.listen(connection)
      await connection.start()
      if (isGivenUp()) return void connection.stop().catch(() => {})

      this.leagues ??= await this.server.getLeagues()
      await connection.invoke('SubscribeToLeagues', this.leagues)
      if (isGivenUp()) return
      // A link to a match the server rejects must not take the scores down with it, so that failure is ignored.
      const watched = this.watched
      if (watched) void connection.invoke('SubscribeToMatch', watched.leagueCode, watched.matchId).catch(() => {})

      this.isLive = true
      this.connectFailures = 0
      this.events.connection(connection.connectionId)
      this.tellStatus()
      void this.load(true)
      if (this.wasLive) watched?.onMissed()
      this.wasLive = true
    } catch {
      if (isGivenUp()) return
      // Perhaps the server follows other leagues than before.
      this.leagues = null
      this.disconnect()
      this.connectAgain()
    }
  }

  private connectAgain() {
    const failures = this.connectFailures++
    this.tellStatus()
    this.later('connect', spread(backoff(failures)), () => void this.connect())
    // One that is planned stays: put off by every attempt to connect it would never come.
    if (this.timers.poll === undefined) this.planNextLoad()
  }

  private disconnect() {
    const connection = this.connection
    this.connection = null
    if (this.isLive) {
      this.isLive = false
      this.events.connection(null)
    }
    void connection?.stop().catch(() => {})
  }

  private listen(connection: LiveConnection) {
    connection.on('MatchUpdated', (message: MatchUpdatedMessage) => {
      const previous = this.known.get(message.match.id)
      this.known.set(message.match.id, message.match)
      // The scores first: no trouble with an alert may keep them from the screen.
      this.apply({ type: 'update', message })
      this.events.updated(message, previous)
    })
    connection.on('MatchListChanged', (message: MatchListChangedMessage) => this.listChanged(message))
    connection.on('AccountChanged', () => this.events.accountChanged())
    connection.on('MatchDetailUpdated', (detail: MatchDetail) => {
      const watched = this.watched
      if (watched?.leagueCode === detail.match.leagueCode && watched.matchId === detail.match.id) watched.onDetail(detail)
    })
    connection.onclose(() => {
      // Closed by us, it is not this one any more.
      if (this.connection !== connection) return
      this.stop('poll')
      this.disconnect()
      this.connectAgain()
    })
  }

  private listChanged({ date }: MatchListChangedMessage) {
    this.days.delete(date)
    // Today's list also has what is still in play of yesterday's.
    const day = this.day()
    if (date !== day && !(this.offset === 0 && date === addDays(day, -1))) return
    if (this.timers.list === undefined) this.later('list', ListSettleMs + Math.random() * ListSettleMs, () => void this.load(true))
  }

  private day() {
    return addDays(istanbulToday(), this.offset)
  }

  private apply(action: ScoresAction) {
    const before = this.state
    this.state = scoresReducer(before, action)
    if (looksDifferent(before, this.state)) this.events.scores(this.state)
  }

  /** @param isQuiet A refresh behind the scenes: what is on screen stays as it is until the new data is in. */
  private async load(isQuiet = false) {
    if (this.isDisposed || !this.isAwake) return
    this.stop('poll')
    this.stop('list')
    const mine = ++this.asked
    const { offset, dayLoads } = this
    const day = this.day()
    this.events.date(day)
    this.apply(isQuiet ? { type: 'refreshing' } : { type: 'loading', known: this.days.get(day) })
    if (!isQuiet && this.current?.date !== day) this.current = null

    try {
      const loaded = await this.fetch(day, offset, dayLoads.signal)
      if (this.isDisposed) return
      // Requests can overtake each other. One that was asked for before the one on the screen says nothing new.
      if (offset !== this.offset || mine < this.shown) return this.apply({ type: 'dropped' })

      this.shown = mine
      this.loadFailures = 0
      this.current = { ...loaded, date: day }
      this.days.set(day, loaded)
      for (const match of loaded.leagues.flatMap(league => league.matches)) this.known.set(match.id, match)
      this.apply({ type: 'loaded', ...loaded })
      this.events.error(null)
      if (loaded.completeness === 'Complete') this.loadAhead(day, offset)
    } catch (error) {
      if (this.isDisposed) return
      this.apply({ type: 'dropped' })
      // The day was changed; the request for the new one goes on from here.
      if (isAbortError(error)) return
      this.loadFailures++
      this.events.error(error)
    }
    this.tellStatus()
    this.planNextLoad()
  }

  private async fetch(day: string, offset: number, signal: AbortSignal): Promise<LoadedDay> {
    if (offset !== 0 || istanbulHour() >= YesterdayIsOverAtHour) {
      const { leagues, completeness, missingLeagues } = await this.server.getDay(offset === 0 ? undefined : day, signal)
      return { leagues, completeness, missingLeagues }
    }
    const [{ leagues, completeness, missingLeagues }, live, order] = await Promise.all([
      this.server.getDay(undefined, signal), this.server.getLive(signal), this.leagues ?? this.server.getLeagues(),
    ])
    this.leagues ??= order
    return { leagues: mergeLeagues(leagues, live, order), completeness, missingLeagues }
  }

  /** The days either side, so the next click on an arrow shows its day at once. Failures don't matter here. */
  private loadAhead(day: string, offset: number) {
    for (const step of [-1, 1]) {
      const next = addDays(day, step)
      if (offset + step === 0 || Math.abs(offset + step) > this.maxDaysAway || this.days.get(next) || this.daysAhead.has(next)) continue
      this.daysAhead.add(next)
      void this.server.getDay(next, this.dayLoads.signal)
        .then(({ leagues, completeness, missingLeagues }) => this.days.set(next, { leagues, completeness, missingLeagues }), () => {})
        .finally(() => this.daysAhead.delete(next))
    }
  }

  /** When to ask again. With a live connection and everything there: not at all, the server says when something changes. */
  private planNextLoad() {
    this.stop('poll')
    if (this.isDisposed || !this.isAwake || !this.isVisible) return
    const wait = this.nextLoadIn()
    if (wait === null) return
    this.later('poll', spread(wait), () => {
      void this.load(this.current !== null)
      if (!this.isLive) this.watched?.onMissed()
    })
  }

  private nextLoadIn(): number | null {
    if (this.loadFailures > 0) return backoff(this.loadFailures, PollMs.quiet)
    // The first answer is still on its way.
    if (!this.current) return null
    const { completeness, leagues } = this.current
    if (completeness === 'Loading') return RecheckMs.Loading
    if (this.isLive) return completeness === 'Partial' ? RecheckMs.Partial : null
    return leagues.some(league => league.matches.some(match => isInPlay(match.status))) ? PollMs.inPlay : PollMs.quiet
  }

  private tellStatus() {
    if (this.isDisposed) return
    this.events.status(
      this.isLive ? 'live'
      : this.loadFailures > 0 ? 'offline'
      // One or two failed attempts are over in moments and need no other word.
      : this.connectFailures > 2 && this.current ? 'polling'
      : this.wasLive ? 'reconnecting'
      : 'connecting',
    )
  }

  private later(name: keyof typeof this.timers, ms: number, action: () => void) {
    clearTimeout(this.timers[name])
    this.timers[name] = setTimeout(() => {
      delete this.timers[name]
      action()
    }, ms)
  }

  private stop(name: keyof typeof this.timers) {
    clearTimeout(this.timers[name])
    delete this.timers[name]
  }
}
