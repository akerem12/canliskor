import { useEffect, useId, useState } from 'react'
import type { Match, MatchEvent, MatchStat, Score, Team } from '../api/types'
import { isInPlay } from '../api/types'
import { MatchAlertButton } from '../alerts/AlertControls'
import { getExpectedLineups, getSquad, getStandings } from '../api/http'
import { prefetch, useFetch } from '../api/useFetch'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import type { WatchMatch } from '../live/useLiveScores'
import { useMatchDetail } from '../live/useMatchDetail'
import type { Scorer } from '../matchEvents'
import { assistOf, isGoal, scorersBySide, shortPlayerName, withRunningScore } from '../matchEvents'
import { PlayerName } from '../players/PlayerName'
import { formatTime } from '../time'
import type { Route } from '../route'
import { tabFromUrl, writeTabToUrl } from '../urlTab'
import { EmptyState, OwnGoalMark, Skeleton, TeamLogo } from './common'
import { AlertTriangleIcon, BallIcon, BarChartIcon, CloseIcon, SubArrowsIcon } from './Icons'
import { Lineups } from './Lineups'
import { MatchOverview } from './MatchOverview'
import { Squads } from './Squads'
import { StandingsTable } from './StandingsTable'
import { TabBar } from './TabBar'

interface Props {
  leagueCode: string
  matchId: string
  leagueName: string | undefined
  /** The match as kept current over SignalR (live clock, score), if it is on the day being shown. */
  pushed: Match | undefined
  watchMatch: WatchMatch
  onNavigate: (route: Route) => void
  onClose: () => void
}

/** "Half time", "Full time" and the like; nothing before kickoff. */
function statusText(status: Match['status'], t: Dictionary): string {
  switch (status) {
    case 'Live': return t.status.live
    case 'HalfTime': return t.status.halfTime
    case 'Finished': return t.status.fullTime
    case 'Postponed': return t.status.postponed
    case 'Cancelled': return t.status.cancelled
    default: return ''
  }
}

const tabs = ['details', 'lineups', 'stats', 'standings', 'squads'] as const
type Tab = typeof tabs[number]

// Support older shared links containing &tab=events by mapping them into the combined details tab.
const urlTabs = [...tabs, 'events'] as const
function matchTabFromUrl(): Tab | null {
  const raw = tabFromUrl(urlTabs)
  return raw === 'events' ? 'details' : raw
}

const tabLabel = (tab: Tab, t: Dictionary) => ({
  details: t.match.overview,
  lineups: t.match.lineups,
  stats: t.match.statistics,
  standings: t.match.standings,
  squads: t.match.squads,
})[tab]

/** One match on a page of its own: the scoreline, then its details & events, line-ups, statistics, table and squads as tabs. */
export function MatchPage({ leagueCode, matchId, leagueName, pushed, watchMatch, onNavigate, onClose }: Props) {
  const { t } = useI18n()
  const tabIdPrefix = useId()
  const { detail, error, retry } = useMatchDetail(leagueCode, matchId, pushed, watchMatch)
  const [pickedTab, setPickedTab] = useState<Tab>(() => matchTabFromUrl() ?? 'details')
  // Keep opened tabs mounted so switching back doesn't re-fetch standings, squads or possible line-ups.
  const [opened, setOpened] = useState<ReadonlySet<Tab>>(() => new Set([pickedTab]))

  const pickTab = (picked: Tab) => {
    setPickedTab(picked)
    setOpened(previous => new Set(previous).add(picked))
    writeTabToUrl(picked)
  }

  // Honor deep-links (e.g. tapping a line-ups notification while this match is already open).
  useEffect(() => {
    const onPopState = () => {
      const fromUrl = matchTabFromUrl()
      if (fromUrl) {
        setPickedTab(fromUrl)
        setOpened(previous => new Set(previous).add(fromUrl))
      }
    }
    window.addEventListener('popstate', onPopState)
    return () => window.removeEventListener('popstate', onPopState)
  }, [])

  // The pushed match has the live clock; the detail's copy may be up to one refresh behind.
  const match = pushed ?? detail?.match
  const tab = pickedTab

  useEffect(() => {
    if (!match) return
    const score = match.score ? `${match.score.home}-${match.score.away}` : 'vs'
    document.title = `${match.homeTeam.shortName} ${score} ${match.awayTeam.shortName} · CanlıSkor`
  }, [match])

  // Prefetch possible line-ups in the background for scheduled matches so the tab opens instantly.
  useEffect(() => {
    if (!detail || detail.lineups || match?.status !== 'Scheduled') return
    prefetch(`expected-lineups/${match.leagueCode}/${match.id}`, () => getExpectedLineups(match.leagueCode, match.id))
  }, [detail, match?.id, match?.leagueCode, match?.status])

  const prefetchTab = (tabId: Tab) => {
    if (!match) return
    if (tabId === 'squads') {
      prefetch(`squad/${match.leagueCode}/${match.homeTeam.id}`, () => getSquad(match.leagueCode, match.homeTeam.id))
      prefetch(`squad/${match.leagueCode}/${match.awayTeam.id}`, () => getSquad(match.leagueCode, match.awayTeam.id))
    } else if (tabId === 'standings') {
      prefetch(`standings/${match.leagueCode}`, () => getStandings(match.leagueCode))
    } else if (tabId === 'lineups' && !detail?.lineups && match.status === 'Scheduled') {
      prefetch(`expected-lineups/${match.leagueCode}/${match.id}`, () => getExpectedLineups(match.leagueCode, match.id))
    }
  }

  const tabOptions = tabs.map(known => ({ id: known, label: tabLabel(known, t) }))

  return (
    <main id="main-content" className="detail" aria-label={match ? t.match.versus(match.homeTeam.name, match.awayTeam.name) : t.match.details}>
      <div className="match-hero">
        <header className="detail__top">
          <button className="page__back" onClick={onClose}>{t.common.back}</button>
          <span className="detail__actions">
            {match && <MatchAlertButton match={match} />}
            <button className="page__crumb" onClick={() => onNavigate({ view: 'league', leagueCode })}>{leagueName ?? leagueCode}</button>
          </span>
        </header>

        {match
          ? <Scoreline match={match} onOpenTeam={teamId => onNavigate({ view: 'team', leagueCode, teamId })} />
          : !error && <Skeleton rows={4} height={22} />}
        {detail && match && <Scorers events={detail.events} leagueCode={match.leagueCode} />}
      </div>
      {match && !detail && !error && <Skeleton rows={6} />}
      {error && !detail && <EmptyState icon={<AlertTriangleIcon size={28} />} title={t.match.cantLoad} hint={t.match.cantLoadHint} onRetry={retry} />}

      {detail && match && (
        <>
          <TabBar
            className="tabs detail__tabs"
            ariaLabel={t.match.sections}
            options={tabOptions}
            active={tab}
            onChange={pickTab}
            onHover={prefetchTab}
            idPrefix={tabIdPrefix}
          />

          {opened.has('details') && (
            <div role="tabpanel" id={`${tabIdPrefix}-panel-details`} aria-labelledby={`${tabIdPrefix}-tab-details`} hidden={tab !== 'details'}>
              <MatchOverview
                detail={detail}
                match={match}
                events={<Events events={detail.events} match={match} />}
                eventsFirst={match.status !== 'Scheduled' || detail.events.some(e => e.type !== 'PenaltyAwarded' && e.type !== 'PenaltyCancelled')}
              />
            </div>
          )}
          {opened.has('lineups') && (
            <div role="tabpanel" id={`${tabIdPrefix}-panel-lineups`} aria-labelledby={`${tabIdPrefix}-tab-lineups`} hidden={tab !== 'lineups'}>
              <Lineups lineups={detail.lineups} match={match} />
            </div>
          )}
          {opened.has('stats') && (
            <div role="tabpanel" id={`${tabIdPrefix}-panel-stats`} aria-labelledby={`${tabIdPrefix}-tab-stats`} hidden={tab !== 'stats'}>
              {detail.stats.length > 0
                ? <Stats stats={detail.stats} match={match} />
                : <p className="detail__empty">{t.match.statsLater}</p>}
            </div>
          )}
          {opened.has('standings') && (
            <div role="tabpanel" id={`${tabIdPrefix}-panel-standings`} aria-labelledby={`${tabIdPrefix}-tab-standings`} hidden={tab !== 'standings'}>
              <MatchStandings match={match} onNavigate={onNavigate} />
            </div>
          )}
          {opened.has('squads') && (
            <div role="tabpanel" id={`${tabIdPrefix}-panel-squads`} aria-labelledby={`${tabIdPrefix}-tab-squads`} hidden={tab !== 'squads'}>
              <Squads match={match} />
            </div>
          )}
          {tab !== 'squads' && tab !== 'standings' && <p className="detail__updated">{t.common.updated(formatTime(detail.lastUpdatedUtc))}</p>}
        </>
      )}
    </main>
  )
}

/** The competition's table, the two teams' rows marked; in a group stage, only their groups. */
function MatchStandings({ match, onNavigate }: { match: Match; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const standings = useFetch(`standings/${match.leagueCode}`, signal => getStandings(match.leagueCode, signal))

  return (
    <section aria-label={t.match.standings}>
      {standings.loading && <Skeleton rows={12} />}
      {standings.error && <EmptyState icon={<BarChartIcon size={28} />} title={t.leagues.tableUnavailable} hint={t.leagues.sourceBusy} onRetry={standings.retry} />}
      {standings.data && (standings.data.groups.length === 0
        ? <EmptyState icon={<BarChartIcon size={28} />} title={t.leagues.noTable} hint={t.leagues.noTableHintTeam} />
        : <StandingsTable standings={standings.data} teamIds={[match.homeTeam.id, match.awayTeam.id]} onNavigate={onNavigate} />)}
    </section>
  )
}

function Scoreline({ match, onOpenTeam }: { match: Match; onOpenTeam: (teamId: string) => void }) {
  const { t } = useI18n()
  const live = isInPlay(match.status)
  const status = match.status === 'Live' ? (match.clock ?? t.status.live) : statusText(match.status, t)

  return (
    <div className={live ? 'scoreline scoreline--live' : 'scoreline'}>
      <TeamBadge team={match.homeTeam} onOpen={onOpenTeam} />
      <div className="scoreline__center">
        <span className="scoreline__score">
          {match.score ? `${match.score.home} - ${match.score.away}` : formatTime(match.kickoff)}
        </span>
        <span className="scoreline__status">
          {match.status === 'Live' && <span className="pulse" aria-hidden />}
          {status}
        </span>
      </div>
      <TeamBadge team={match.awayTeam} onOpen={onOpenTeam} />
    </div>
  )
}

/** Who scored and when, under each team's crest, so nobody has to open Events for it. Nothing at all without goals. */
function Scorers({ events, leagueCode }: { events: MatchEvent[]; leagueCode: string }) {
  const { t } = useI18n()
  const { home, away } = scorersBySide(events)
  if (home.length === 0 && away.length === 0) return null

  return (
    <section className="scorers" aria-label={t.match.scorers}>
      <ul className="scorers__side scorers__side--home">
        {home.map((scorer, i) => <ScorerLine key={scorer.playerId ?? `${scorer.name ?? 'unknown'}-${i}`} scorer={scorer} leagueCode={leagueCode} />)}
      </ul>
      <span className="scorers__ball" aria-hidden><BallIcon size={13} /></span>
      <ul className="scorers__side scorers__side--away">
        {away.map((scorer, i) => <ScorerLine key={scorer.playerId ?? `${scorer.name ?? 'unknown'}-${i}`} scorer={scorer} leagueCode={leagueCode} />)}
      </ul>
    </section>
  )
}

function ScorerLine({ scorer, leagueCode }: { scorer: Scorer; leagueCode: string }) {
  const { t } = useI18n()
  const name = scorer.name ?? t.match.unknownPlayer

  return (
    <li className="scorers__line">
      <span className="scorers__name">
        <PlayerName leagueCode={leagueCode} playerId={scorer.playerId} name={name} label={shortPlayerName(name)} />
      </span>
      <span className="scorers__minutes">
        {scorer.goals.map((goal, i) => (
          <span key={i} className="scorers__goal">
            {goal.clock}
            {goal.type === 'PenaltyGoal' && <span title={t.match.penaltyTitle}> {t.match.penaltyShort}</span>}
            {goal.type === 'OwnGoal' && <span className="scorers__own-goal" title={t.lineups.ownGoal}> {t.match.ownGoal}</span>}
            {i < scorer.goals.length - 1 && ', '}
          </span>
        ))}
      </span>
    </li>
  )
}

function TeamBadge({ team, onOpen }: { team: Team; onOpen: (teamId: string) => void }) {
  const { t } = useI18n()

  return (
    <button className="scoreline__team" onClick={() => onOpen(team.id)} title={t.match.teamTitle(team.name)}>
      <TeamLogo team={team} size={56} />
      <span>{team.name}</span>
    </button>
  )
}

function Events({ events: all, match }: { events: MatchEvent[]; match: Match }) {
  const { t } = useI18n()
  const events = all.filter(e => e.type !== 'PenaltyAwarded' && e.type !== 'PenaltyCancelled')

  return (
    <section className="overview__card" aria-label={t.match.eventsLabel}>
      <header className="overview__head">
        <h3>{t.match.events}</h3>
      </header>
      {events.length === 0 ? (
        <p className="detail__empty">
          {match.status === 'Scheduled' ? t.match.eventsLater(formatTime(match.kickoff)) : t.match.noEvents}
        </p>
      ) : (
        <ol className="events">
          {withRunningScore(events).map(({ event, score }, i) => (
            <EventRow key={`${event.type}-${event.side}-${event.clock}-${event.playerId ?? event.player ?? ''}-${i}`} event={event} score={score} leagueCode={match.leagueCode} />
          ))}
        </ol>
      )}
    </section>
  )
}

function EventRow({ event, score, leagueCode }: { event: MatchEvent; score: Score; leagueCode: string }) {
  const side = event.side === 'Home' ? 'home' : 'away'
  return (
    <li className={`event event--${side}${isGoal(event) ? ' event--goal' : ''}`}>
      <span className="event__clock">{event.clock}</span>
      <span className="event__content">
        <EventIcon type={event.type} />
        <span className="event__text">
          <EventText event={event} leagueCode={leagueCode} />
        </span>
        {isGoal(event) && <span className="event__score">{score.home} - {score.away}</span>}
      </span>
    </li>
  )
}

function EventIcon({ type }: { type: MatchEvent['type'] }) {
  const { t } = useI18n()

  switch (type) {
    case 'YellowCard':
      return <span className="card card--yellow" role="img" aria-label={t.match.yellowCard} />
    case 'RedCard':
      return <span className="card card--red" role="img" aria-label={t.match.redCard} />
    case 'Substitution':
      return <span className="event__icon event__icon--sub" role="img" aria-label={t.match.substitution}><SubArrowsIcon size={14} /></span>
    case 'OwnGoal':
      return <OwnGoalMark />
    case 'PenaltyMissed':
      return <span className="event__icon" role="img" aria-label={t.match.penaltyMissed}><CloseIcon size={13} className="event__miss-icon" /></span>
    default:
      return <span className="event__icon event__icon--goal" role="img" aria-label={t.match.goal}><BallIcon size={14} /></span>
  }
}

function EventText({ event, leagueCode }: { event: MatchEvent; leagueCode: string }) {
  const { t } = useI18n()
  const player = <PlayerName leagueCode={leagueCode} playerId={event.playerId} name={event.player ?? t.match.unknownPlayer} />
  const assist = assistOf(event)

  switch (event.type) {
    case 'Substitution':
      return (
        <>
          <span className="event__in"><span aria-hidden>▲</span> {player}</span>
          {event.relatedPlayer && (
            <span className="event__out">
              <span aria-hidden>▼</span> <PlayerName leagueCode={leagueCode} playerId={event.relatedPlayerId} name={event.relatedPlayer} />
            </span>
          )}
        </>
      )
    case 'PenaltyGoal':
      return <span className="event__player">{player} <span className="event__note">{t.match.penalty}</span></span>
    case 'PenaltyMissed':
      return <span className="event__player">{player} <span className="event__note">{t.match.penaltyMissed}</span></span>
    case 'OwnGoal':
      return <span className="event__player">{player} <span className="event__note event__note--own-goal" title={t.lineups.ownGoal}>{t.match.ownGoal}</span></span>
    case 'Goal':
      return (
        <>
          <span className="event__player">{player}</span>
          {assist && (
            <span className="event__assist">
              <span className="assist-badge" role="img" aria-label={t.match.assist} title={t.match.assist}>A</span>
              <PlayerName leagueCode={leagueCode} playerId={assist.playerId} name={assist.name} />
            </span>
          )}
        </>
      )
    default:
      return <span className="event__player">{player}</span>
  }
}

const attackingStatTypes = new Set<MatchStat['type']>(['Shots', 'ShotsOnTarget', 'BlockedShots', 'Corners', 'Offsides'])
const passingStatTypes = new Set<MatchStat['type']>(['TotalPasses', 'AccuratePasses', 'PassAccuracy', 'Crosses', 'LongBalls'])
const defenseStatTypes = new Set<MatchStat['type']>(['Tackles', 'Interceptions', 'Clearances', 'Saves', 'Fouls', 'YellowCards', 'RedCards'])

function Stats({ stats, match }: { stats: MatchStat[]; match: Match }) {
  const { t } = useI18n()
  const possession = stats.find(s => s.type === 'Possession')
  const attacking = stats.filter(s => attackingStatTypes.has(s.type))
  const passing = stats.filter(s => passingStatTypes.has(s.type))
  const defense = stats.filter(s => defenseStatTypes.has(s.type))
  const other = stats.filter(
    s => s.type !== 'Possession' && !attackingStatTypes.has(s.type) && !passingStatTypes.has(s.type) && !defenseStatTypes.has(s.type),
  )

  const formatStat = (type: MatchStat['type'], value: number) =>
    type === 'PassAccuracy' ? `${value.toFixed(value % 1 === 0 ? 0 : 1)}%` : String(value)

  const renderGroup = (title: string | null, items: MatchStat[]) => {
    if (items.length === 0) return null
    return (
      <div className="stats-group">
        {title && <h3 className="stats-group__title">{title}</h3>}
        <dl className="stats">
          {items.map(stat => {
            const total = stat.home + stat.away
            const homeShare = total > 0 ? (stat.home / total) * 100 : 50
            const awayShare = 100 - homeShare
            const homeLeads = stat.home > stat.away
            const awayLeads = stat.away > stat.home
            return (
              <div key={stat.type} className="stat">
                <dt className="stat__label">{t.match.stats[stat.type]}</dt>
                <dd className="stat__values">
                  <span className={homeLeads ? 'stat__num stat__num--lead' : awayLeads ? 'stat__num stat__num--trail' : 'stat__num'}>{formatStat(stat.type, stat.home)}</span>
                  <span className="stat__bar" aria-hidden>
                    <span className="stat__bar-home" style={{ width: `${homeShare}%` }} />
                    <span className="stat__bar-away" style={{ width: `${awayShare}%` }} />
                  </span>
                  <span className={awayLeads ? 'stat__num stat__num--lead' : homeLeads ? 'stat__num stat__num--trail' : 'stat__num'}>{formatStat(stat.type, stat.away)}</span>
                </dd>
              </div>
            )
          })}
        </dl>
      </div>
    )
  }

  return (
    <section aria-label={t.match.statistics} className="stats-section">
      {possession && (() => {
        const homePct = Math.round(possession.home)
        const awayPct = Math.round(possession.away)
        return (
          <div className="stat-possession">
            <div className="stat-possession__head">
              <span className="stat-possession__team">{match.homeTeam.shortName}</span>
              <span className="stat-possession__label">{t.match.stats.Possession}</span>
              <span className="stat-possession__team">{match.awayTeam.shortName}</span>
            </div>
            <div className="stat-possession__nums">
              <span className={homePct >= awayPct ? 'stat-possession__pct stat-possession__pct--lead' : 'stat-possession__pct'}>{homePct}%</span>
              <span className={awayPct > homePct ? 'stat-possession__pct stat-possession__pct--lead' : 'stat-possession__pct'}>{awayPct}%</span>
            </div>
            <div className="stat-possession__bar" aria-hidden>
              <span className="stat-possession__fill-home" style={{ width: `${homePct}%` }} />
              <span className="stat-possession__fill-away" style={{ width: `${awayPct}%` }} />
            </div>
          </div>
        )
      })()}
      {renderGroup(t.match.statsGroups.attacking, attacking)}
      {renderGroup(t.match.statsGroups.passing, passing)}
      {renderGroup(t.match.statsGroups.defenseDiscipline, defense)}
      {renderGroup(null, other)}
    </section>
  )
}
