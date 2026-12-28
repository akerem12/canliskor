import { useMemo, useState } from 'react'
import type { KeyboardEvent, PointerEvent, ReactNode } from 'react'
import { getMatchAnalysis } from '../api/http'
import type { Match, MatchAction, MatchAnalysis, MatchDetail, MatchEvent, Side } from '../api/types'
import { isInPlay } from '../api/types'
import { usePolled } from '../api/usePolled'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import type { GoalsExpected, PlacedShot, Pressure } from '../matchAnalysis'
import { depthOf, expectedAt, goalsExpected, isOnTarget, isShot, minuteAt, nearestShot, Pitch, placedShots, pressure, stepPath } from '../matchAnalysis'
import type { MatchAxis } from '../matchClock'
import { clockOf } from '../matchClock'
import { PlayerName } from '../players/PlayerName'
import { TeamLogo } from './common'
import { BallIcon } from './Icons'
import './charts.css'

const WhilePlayingMs = 30_000

/** The match's shots and corners as charts: pressure, expected goals and where the shots were taken, as far as each is known. */
export function MatchCharts({ match, detail }: { match: Match; detail: MatchDetail }) {
  const { t } = useI18n()
  const { data, error } = usePolled(
    `analysis/${match.leagueCode}/${match.id}`,
    signal => getMatchAnalysis(match.leagueCode, match.id, signal),
    () => (isInPlay(match.status) ? WhilePlayingMs : null),
    `${match.status}|${match.score?.home}-${match.score?.away}`,
  )
  if (error) return <p className="detail__empty">{t.analysis.unavailable}</p>
  if (!data) return null

  const counted = detail.stats.find(stat => stat.type === 'Shots')
  return <Charts match={match} analysis={data} events={detail.events} shots={counted ? counted.home + counted.away : null} />
}

/** @param shots As many as the statistics count; null if they don't say. */
export function Charts({ match, analysis, events, shots }: { match: Match; analysis: MatchAnalysis; events: MatchEvent[]; shots: number | null }) {
  const { t } = useI18n()
  const until = clockOf(match)
  const pressed = useMemo(() => pressure(analysis, events, until), [analysis, events, until])
  const expected = useMemo(() => goalsExpected(analysis, until), [analysis, until])
  const isObserved = analysis.source === 'Observed'
  const isEmpty = analysis.actions.length === 0
  // Nothing happened yet, or nobody knows when it did; only the second is worth a word. A match that is being watched
  // has its chart from the start: it shows since when.
  if (isEmpty && !(isObserved && until !== null)) return shots ? <p className="detail__empty">{t.analysis.noTimes}</p> : null

  const timed = analysis.actions.filter(isShot).length
  const home = placedShots(analysis.actions, 'Home')
  const away = placedShots(analysis.actions, 'Away')
  const hasPlaces = home.length + away.length > 0

  return (
    <>
      <PressureChart match={match} pressure={pressed} isObserved={isObserved}>
        {shots !== null && timed < shots && <p className="overview__note">{t.analysis.timed(timed, shots)}</p>}
      </PressureChart>
      {expected && <ExpectedGoalsChart match={match} expected={expected} />}
      {hasPlaces && <ShotMaps match={match} home={home} away={away} />}
      {!hasPlaces && !expected && timed > 0 && <p className="detail__empty">{t.analysis.noPlaces}</p>}
      {!isEmpty && <ActionList match={match} analysis={analysis} />}
    </>
  )
}

const teamOf = (match: Match, side: Side) => (side === 'Home' ? match.homeTeam : match.awayTeam)

const xg = (value: number, t: Dictionary) => value.toLocaleString(t.locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 })

const typeOf = (action: MatchAction, t: Dictionary) => (action.isPenalty ? `${t.analysis.types[action.type]} (${t.analysis.penalty})` : t.analysis.types[action.type])

/** Which colour is whose. */
function Legend({ match, figures }: { match: Match; figures?: { home: string; away: string } }) {
  return (
    <ul className="chart__legend">
      {(['Home', 'Away'] as const).map(side => (
        <li key={side}>
          <span className={`chart__key chart__key--${side}`} aria-hidden />
          {teamOf(match, side).shortName}
          {figures && <strong>{side === 'Home' ? figures.home : figures.away}</strong>}
        </li>
      ))}
    </ul>
  )
}

/**
 * What the charts over the match have in common: the minutes below, the breaks as lines, and a minute that can be
 * pointed at, touched, or walked to with the arrow keys.
 */
function MinuteChart({ axis, label, picked, onPick, className, children }: {
  axis: MatchAxis
  label: string
  /** The minute on the axis, 1 for the first. */
  picked: number | null
  onPick: (at: number | null) => void
  className: string
  children: ReactNode
}) {
  const follow = (e: PointerEvent<HTMLDivElement>) => {
    const box = e.currentTarget.getBoundingClientRect()
    onPick(Math.min(axis.length, Math.max(1, Math.ceil(((e.clientX - box.left) / box.width) * axis.length))))
  }
  const walk = (e: KeyboardEvent) => {
    const step = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0
    if (step === 0) return
    e.preventDefault()
    onPick(Math.min(axis.length, Math.max(1, (picked ?? (step > 0 ? 0 : axis.length + 1)) + step)))
  }

  return (
    <>
      <div
        className={`chart__plot ${className}`}
        role="img"
        aria-label={label}
        tabIndex={0}
        onPointerMove={follow}
        onPointerDown={follow}
        onPointerLeave={e => { if (e.pointerType === 'mouse') onPick(null) }}
        onKeyDown={walk}
        onBlur={() => onPick(null)}
      >
        {axis.ticks.slice(1, -1).map(tick => <span key={tick.label} className="chart__break" style={{ left: percent(tick.at / axis.length) }} />)}
        {children}
        {picked !== null && <span className="chart__pointer" style={{ left: percent((picked - 0.5) / axis.length) }} />}
      </div>
      <div className="chart__ticks" aria-hidden>
        {axis.ticks.map((tick, i) => (
          <span key={tick.label} className={i === 0 ? 'chart__tick--first' : tick.at / axis.length > 0.95 ? 'chart__tick--last' : undefined} style={{ left: percent(tick.at / axis.length) }}>{tick.label}</span>
        ))}
      </div>
    </>
  )
}

const percent = (share: number) => `${Math.round(share * 10_000) / 100}%`

function PressureChart({ match, pressure: chart, isObserved, children }: { match: Match; pressure: Pressure; isObserved: boolean; children?: ReactNode }) {
  const { t } = useI18n()
  const [picked, setPicked] = useState<number | null>(null)
  const { axis, minutes, peak, goals } = chart
  const minute = picked === null ? undefined : minuteAt(chart, (picked - 0.5) / axis.length)
  const width = 100 / axis.length
  const height = (value: number) => (value / peak) * 46

  // A goal's shot is one of the actions where they are written down; own goals never are, and counted ones have no name.
  const goalsOf = (at: number) => goals.filter(goal => goal.at === at && (isObserved || goal.event.type === 'OwnGoal')).map(goal => goal.event)
  const said = minute && (!minute.seen ? [t.analysis.notSeen] : [
    ...goalsOf(minute.at).map(goal => `${teamOf(match, goal.side).shortName}: ${goal.type === 'OwnGoal' ? t.lineups.ownGoal : t.analysis.types.Goal}${goal.player ? ` (${goal.player})` : ''}`),
    ...minute.actions.map(action => `${teamOf(match, action.side).shortName}: ${typeOf(action, t)}${action.player ? ` (${action.player})` : ''}`),
  ])

  return (
    <section className="overview__card chart" aria-label={t.analysis.pressure}>
      <header className="overview__head"><h3>{t.analysis.pressure}</h3><Legend match={match} /></header>
      <MinuteChart
        axis={axis}
        className="chart__plot--pressure"
        label={t.analysis.pressureLabel(match.homeTeam.name, match.awayTeam.name)}
        picked={minute?.at ?? null}
        onPick={setPicked}
      >
        <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden>
          {minutes.map(({ at, home, away, seen }) => (seen
            ? (
              <g key={at}>
                {home > 0 && <rect className="chart__bar chart__bar--Home" x={(at - 1) * width + width * 0.14} width={width * 0.72} y={49 - height(home)} height={height(home)} />}
                {away > 0 && <rect className="chart__bar chart__bar--Away" x={(at - 1) * width + width * 0.14} width={width * 0.72} y={51} height={height(away)} />}
              </g>
            )
            : <rect key={at} className="chart__unseen" x={(at - 1) * width} width={width + 0.05} y={0} height={100} />))}
          <line className="chart__zero" x1={0} x2={100} y1={50} y2={50} />
        </svg>
        {goals.map(({ at, event }, i) => (
          <span key={i} className={`chart__goal chart__goal--${event.side}`} style={{ left: percent((at - 0.5) / axis.length) }}><BallIcon size={12} /></span>
        ))}
      </MinuteChart>
      <p className="chart__said" aria-live="polite">
        {minute && <><strong>{axis.clockAt(minute.at)}</strong> {said!.length > 0 ? said!.join(' · ') : t.analysis.nothing}</>}
      </p>
      {children}
      <p className="overview__note">{t.analysis.pressureHow}</p>
      {isObserved && <p className="overview__note">{t.analysis.pressureObserved}</p>}
    </section>
  )
}

function ExpectedGoalsChart({ match, expected }: { match: Match; expected: GoalsExpected }) {
  const { t } = useI18n()
  const [picked, setPicked] = useState<number | null>(null)
  const { axis, home, away, total, missing, end } = expected
  const top = Math.max(1, Math.ceil(Math.max(total.home, total.away) * 1.08 * 2) / 2)
  const at = picked === null ? null : Math.min(picked, Math.ceil(end))
  const shots = at === null ? [] : [...home, ...away].filter(point => point.at === at).map(point => point.action)
  const isOff = (value: number) => `${100 - (value / top) * 100}%`

  // The crests at the ends of the lines keep out of each other's way.
  const gap = 14
  const ends = { Home: 100 - (total.home / top) * 100, Away: 100 - (total.away / top) * 100 }
  const apart = Math.abs(ends.Home - ends.Away)
  if (apart < gap) {
    const push = (gap - apart) / 2
    const homeIsAbove = ends.Home <= ends.Away
    ends.Home += homeIsAbove ? -push : push
    ends.Away += homeIsAbove ? push : -push
  }

  return (
    <section className="overview__card chart" aria-label={t.analysis.expected}>
      <header className="overview__head">
        <h3>{t.analysis.expected}</h3>
        <Legend match={match} figures={{ home: xg(total.home, t), away: xg(total.away, t) }} />
      </header>
      <div className="chart__scaled">
        <div className="chart__scale" aria-hidden>
          <span style={{ top: isOff(top) }}>{top.toLocaleString(t.locale)}</span>
          <span style={{ top: isOff(top / 2) }}>{(top / 2).toLocaleString(t.locale)}</span>
          <span style={{ top: isOff(0) }}>0</span>
        </div>
        <div className="chart__over">
          <MinuteChart
            axis={axis}
            className="chart__plot--expected"
            label={`${match.homeTeam.name} ${xg(total.home, t)}, ${match.awayTeam.name} ${xg(total.away, t)}`}
            picked={at}
            onPick={setPicked}
          >
            <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden>
              {[0, 50, 100].map(y => <line key={y} className={y === 100 ? 'chart__zero' : 'chart__grid'} x1={0} x2={100} y1={y} y2={y} />)}
              <path className="chart__line chart__line--Away" d={stepPath(away, expected, top)} />
              <path className="chart__line chart__line--Home" d={stepPath(home, expected, top)} />
            </svg>
            {([['Home', home], ['Away', away]] as const).flatMap(([side, line]) => line.filter(point => point.action.type === 'Goal').map((point, i) => (
              <span key={`${side}${i}`} className="chart__scored" style={{ left: percent(point.at / axis.length), top: isOff(point.total) }}><BallIcon size={12} /></span>
            )))}
          </MinuteChart>
          {(['Home', 'Away'] as const).map(side => (
            <span key={side} className="chart__end" style={{ left: percent(end / axis.length), top: `calc(var(--plot-height) * ${ends[side] / 100})` }}>
              <TeamLogo team={teamOf(match, side)} size={16} />
            </span>
          ))}
        </div>
      </div>
      <p className="chart__said" aria-live="polite">
        {at !== null && (
          <>
            <strong>{axis.clockAt(at)}</strong> {match.homeTeam.shortName} {xg(expectedAt(home, at), t)} – {xg(expectedAt(away, at), t)} {match.awayTeam.shortName}
            {shots.map((shot, i) => <span key={i}> · {shot.player ?? teamOf(match, shot.side).shortName}: {typeOf(shot, t)}, {xg(shot.expectedGoals!, t)}</span>)}
          </>
        )}
      </p>
      <p className="overview__note">{t.analysis.expectedHow}{missing > 0 && ` ${t.analysis.expectedMissing(missing)}`}</p>
    </section>
  )
}

function ShotMaps({ match, home, away }: { match: Match; home: PlacedShot[]; away: PlacedShot[] }) {
  const { t } = useI18n()
  const depth = depthOf([...home, ...away])
  const hasValues = [...home, ...away].some(({ action }) => action.expectedGoals !== null)

  return (
    <section className="overview__card chart" aria-label={t.analysis.shots}>
      <header className="overview__head">
        <h3>{t.analysis.shots}</h3>
        <ul className="chart__legend">
          <li><svg className="shots__key" viewBox="-3 -3 6 6" aria-hidden><circle className="shot shot--goal" r={1.7} /></svg>{t.analysis.types.Goal}</li>
          <li><svg className="shots__key" viewBox="-3 -3 6 6" aria-hidden><circle className="shot shot--on" r={1.9} /></svg>{t.analysis.types.ShotOnTarget}</li>
          <li><svg className="shots__key" viewBox="-3 -3 6 6" aria-hidden><circle className="shot shot--off" r={1.7} /></svg>{t.analysis.otherShots}</li>
        </ul>
      </header>
      <div className="shots">
        <ShotMap match={match} side="Home" shots={home} depth={depth} />
        <ShotMap match={match} side="Away" shots={away} depth={depth} />
      </div>
      <p className="overview__note">{hasValues ? t.analysis.shotsHow : t.analysis.shotsHowPlain}</p>
    </section>
  )
}

/** The two areas, the arc and the halfway line where the source's figures have them: at 17, 5.8 and 50 of 100. */
const PitchLines = 'M14.35 0V17.85H53.65V0M25 0V6.1H43V0M26.9 17.85A9.15 9.15 0 0 0 41.1 17.85M0 52.5H68'

/** The area of a mark grows with the shot's chances; without a figure all are the same. */
const radiusOf = ({ expectedGoals }: MatchAction) => (expectedGoals === null ? 1.1 : 0.9 + Math.sqrt(expectedGoals) * 2.2)

const keyOf = ({ clock, playerId, x, y }: MatchAction) => `${clock}/${playerId}/${x}/${y}`

function ShotMap({ match, side, shots, depth }: { match: Match; side: Side; shots: PlacedShot[]; depth: number }) {
  const { t } = useI18n()
  // By what it is, not the object: in a live match the shots are new ones every time.
  const [picked, setPicked] = useState<string | null>(null)
  const shot = shots.find(({ action }) => keyOf(action) === picked) ?? null
  const team = teamOf(match, side)
  const summary = t.analysis.shotsOf(shots.length, shots.filter(({ action }) => isOnTarget(action)).length)

  // The last one pointed at stays: its player can be opened from the line below.
  const follow = (e: PointerEvent<SVGSVGElement>) => {
    const box = e.currentTarget.getBoundingClientRect()
    const near = nearestShot(shots, ((e.clientX - box.left) / box.width) * Pitch.width, ((e.clientY - box.top) / box.height) * depth, 5)
    if (near) setPicked(keyOf(near.action))
  }

  return (
    <figure className={`shots__side shots__side--${side}`}>
      <figcaption><TeamLogo team={team} size={18} /><strong>{team.shortName}</strong><span>{shots.length > 0 ? summary : t.analysis.noShots}</span></figcaption>
      <svg viewBox={`0 0 ${Pitch.width} ${depth}`} role="img" aria-label={`${team.name}: ${summary}`} onPointerMove={follow} onPointerDown={follow}>
        <g className="shots__pitch">
          <path d={`M0.2 ${depth}V0.2H67.8V${depth}${PitchLines}`} />
          <path className="shots__goal" d="M30.7 0.4H37.3" />
        </g>
        {shots.map(({ action, x, y }, i) => (
          <circle key={i} className={`shot shot--${action.type === 'Goal' ? 'goal' : isOnTarget(action) ? 'on' : 'off'}`} cx={x} cy={y} r={radiusOf(action)} />
        ))}
        {shot && <circle className="shot__picked" cx={shot.x} cy={shot.y} r={radiusOf(shot.action) + 1.1} />}
      </svg>
      <p className="chart__said" aria-live="polite">
        {shot ? (
          <>
            <strong>{shot.action.clock}</strong>{' '}
            {shot.action.player && <><PlayerName leagueCode={match.leagueCode} playerId={shot.action.playerId} name={shot.action.player} /> · </>}
            {typeOf(shot.action, t)}
            {shot.action.expectedGoals !== null && ` · ${t.analysis.xg} ${xg(shot.action.expectedGoals, t)}`}
          </>
        ) : shots.length > 0 && t.analysis.pickShot}
      </p>
    </figure>
  )
}

/** Everything the charts are made of, for whoever would rather read it. */
function ActionList({ match, analysis }: { match: Match; analysis: MatchAnalysis }) {
  const { t } = useI18n()
  const hasPlayers = analysis.actions.some(action => action.player !== null)
  const hasValues = analysis.actions.some(action => action.expectedGoals !== null)

  return (
    <details className="overview__card chart__list">
      <summary>{t.analysis.list}</summary>
      <div className="table-wrap">
        <table className="chart__table">
          <thead>
            <tr>
              <th scope="col">{t.analysis.minute}</th>
              <th scope="col">{t.analysis.team}</th>
              <th scope="col">{t.analysis.what}</th>
              {hasPlayers && <th scope="col">{t.analysis.player}</th>}
              {hasValues && <th scope="col">{t.analysis.xg}</th>}
            </tr>
          </thead>
          <tbody>
            {analysis.actions.map((action, i) => (
              <tr key={i}>
                <td>{action.clock}</td>
                <td>{teamOf(match, action.side).shortName}</td>
                <td>{typeOf(action, t)}</td>
                {hasPlayers && <td>{action.player && <PlayerName leagueCode={match.leagueCode} playerId={action.playerId} name={action.player} />}</td>}
                {hasValues && <td>{action.expectedGoals !== null && xg(action.expectedGoals, t)}</td>}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </details>
  )
}
