import { useId, useMemo, useState } from 'react'
import type { KeyboardEvent, PointerEvent } from 'react'
import type { Match, MatchDetail, MatchMomentum, Side } from '../api/types'
import { isInPlay } from '../api/types'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import type { MomentumChart, MomentumMark, MomentumMinute } from '../momentum'
import { momentumChart, nearestMinute, onTop, shareOnTop } from '../momentum'
import { TeamLogo } from './common'
import { BallIcon, InfoIcon } from './Icons'
import './momentum.css'

const percent = (share: number) => `${Math.round(share * 10_000) / 100}%`
const teamOf = (match: Match, side: Side) => (side === 'Home' ? match.homeTeam : match.awayTeam)

/**
 * Which side is on top, minute by minute. Nothing before kickoff; if it isn't known when anything happened, a word about
 * why instead of a chart made up from the totals.
 */
export function Momentum({ match, detail }: { match: Match; detail: MatchDetail }) {
  const { t } = useI18n()
  const isOver = match.status === 'Finished'
  if (!(isOver || isInPlay(match.status)) || detail.momentum === undefined) return null
  if (detail.momentum) return <MomentumCard match={match} detail={detail} momentum={detail.momentum} />

  return (
    <section className="overview__card momentum" aria-label={t.momentum.title}>
      <header className="overview__head"><h3>{t.momentum.title}</h3></header>
      <p className="momentum__missing">{isOver ? t.momentum.missing : t.momentum.waiting}</p>
    </section>
  )
}

function MomentumCard({ match, detail, momentum }: { match: Match; detail: MatchDetail; momentum: MatchMomentum }) {
  const { t } = useI18n()
  const explanationId = useId()
  const [isExplained, setIsExplained] = useState(false)
  const chart = useMemo(() => momentumChart(momentum, detail.events), [momentum, detail.events])
  const shares = shareOnTop(chart)
  const isObserved = momentum.source === 'Observed'
  const counted = detail.stats.find(stat => stat.type === 'Shots')
  const timed = momentum.actions.filter(action => action.type !== 'Corner').length
  const summary = shares && t.momentum.shares(match.homeTeam.shortName, shares.home, match.awayTeam.shortName, shares.away)

  return (
    <section className="overview__card momentum" aria-label={t.momentum.title}>
      <header className="overview__head">
        <div className="momentum__title">
          <h3>{t.momentum.title}</h3>
          <button
            className="momentum__info"
            aria-label={t.momentum.how}
            title={t.momentum.how}
            aria-expanded={isExplained}
            aria-controls={explanationId}
            onClick={() => setIsExplained(shown => !shown)}
          >
            <InfoIcon size={17} />
          </button>
        </div>
        <ul className="momentum__legend">
          {(['Home', 'Away'] as const).map(side => (
            <li key={side}><span className={`momentum__key momentum__key--${side}`} aria-hidden />{teamOf(match, side).shortName}</li>
          ))}
        </ul>
      </header>

      <div id={explanationId} className="momentum__explanation" hidden={!isExplained}>
        <p>{t.momentum.explained}</p>
        <p>{momentum.hasPossession ? t.momentum.withPossession : t.momentum.withoutPossession}</p>
        {isObserved && <p>{t.momentum.observed}</p>}
        <p>{t.momentum.own(momentum.version)}</p>
      </div>

      <div className="momentum__chart">
        <div className="momentum__sides" aria-hidden>
          <TeamLogo team={match.homeTeam} size={22} />
          <TeamLogo team={match.awayTeam} size={22} />
        </div>
        <Plot match={match} chart={chart} summary={summary} />
      </div>

      {summary && <p className="momentum__summary">{summary}</p>}
      {chart.unseen.length > 0 && <p className="overview__note"><span className="momentum__hatch momentum__hatch--key" aria-hidden />{t.momentum.unseen}</p>}
      {isObserved && counted && timed < counted.home + counted.away && <p className="overview__note">{t.momentum.timed(timed, counted.home + counted.away)}</p>}
    </section>
  )
}

/** The bars themselves. A minute can be pointed at, touched, or walked to with the arrow keys. */
function Plot({ match, chart, summary }: { match: Match; chart: MomentumChart; summary: string | null }) {
  const { t } = useI18n()
  // By its clock, not the object: in a live match the minutes are new ones every time.
  const [pickedClock, setPickedClock] = useState<string | null>(null)
  const { minutes, length, peak, ticks, breaks, unseen } = chart
  const picked = minutes.find(minute => minute.clock === pickedClock)
  const now = isInPlay(match.status) ? minutes.at(-1) : undefined
  const at = now ? (now.x + 1) / length : 0
  // The label's share of the chart's width on the smallest phone: 89' or 90'+4'.
  const wide = now && now.clock.length > 3 ? 0.22 : 0.13
  const isUnderClock = (x: number) => now !== undefined && Math.abs(x / length - (at + wide * (0.5 - at))) < wide / 2 + 0.05
  const height = (net: number) => Math.max(1.5, (Math.abs(net) / peak) * 40)

  const follow = (e: PointerEvent<HTMLDivElement>) => {
    const box = e.currentTarget.getBoundingClientRect()
    setPickedClock(nearestMinute(chart, (e.clientX - box.left) / box.width)?.clock ?? null)
  }
  const walk = (e: KeyboardEvent) => {
    const step = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0
    if (step === 0 || minutes.length === 0) return
    e.preventDefault()
    const from = picked ? minutes.indexOf(picked) : step > 0 ? -1 : minutes.length
    setPickedClock(minutes[Math.min(minutes.length - 1, Math.max(0, from + step))].clock)
  }

  return (
    <div className="momentum__over">
      <div
        className="momentum__plot"
        role="img"
        aria-label={[t.momentum.label(match.homeTeam.name, match.awayTeam.name), summary].filter(Boolean).join(' ')}
        tabIndex={0}
        onPointerMove={follow}
        onPointerDown={follow}
        onPointerLeave={e => { if (e.pointerType === 'mouse') setPickedClock(null) }}
        onKeyDown={walk}
        onBlur={() => setPickedClock(null)}
      >
        {unseen.map(({ from, to }) => <span key={from} className="momentum__hatch" style={{ left: percent(from / length), width: percent((to - from) / length) }} />)}
        {breaks.map(x => <span key={x} className="momentum__break" style={{ left: percent(x / length) }} />)}
        <svg viewBox={`0 0 ${length} 100`} preserveAspectRatio="none" aria-hidden>
          {minutes.map(minute => {
            const { clock, x, net } = minute
            if (!net) return null
            return <rect key={clock} className={`momentum__bar momentum__bar--${net > 0 ? 'Home' : 'Away'}${minute === picked ? ' momentum__bar--picked' : ''}`} x={x + 0.13} width={0.74} y={net > 0 ? 50 - height(net) : 50} height={height(net)} />
          })}
          <line className="momentum__zero" x1={0} x2={length} y1={50} y2={50} />
        </svg>
        {now && <span className="momentum__now" style={{ left: percent((now.x + 1) / length) }} />}
        {picked && <span className="momentum__pointer" style={{ left: percent((picked.x + 0.5) / length) }} />}
        <Marks chart={chart} />
      </div>
      <div className={ticks.length > 8 ? 'momentum__ticks momentum__ticks--many' : 'momentum__ticks'} aria-hidden>
        {ticks.map(({ x, label }) => (
          <span key={label} style={{ left: percent(x / length), visibility: isUnderClock(x) ? 'hidden' : undefined }}>{label}</span>
        ))}
        {/* Moved by its own place, so that it ends where the chart does. */}
        {now && (
          <span className="momentum__clock" style={{ left: percent(at), transform: `translateX(-${percent(at)})` }}>{now.clock}</span>
        )}
      </div>
      <div aria-live="polite">
        {picked && <Tip match={match} minute={picked} place={(picked.x + 0.5) / length} />}
      </div>
    </div>
  )
}

/** Goals and red cards at the edge of their side; those too near to each other stand one below the other. */
function Marks({ chart: { minutes, length } }: { chart: MomentumChart }) {
  const levels: Record<Side, { x: number; level: number }> = { Home: { x: -10, level: 0 }, Away: { x: -10, level: 0 } }
  return minutes.flatMap(({ x, marks }) => marks.map(({ side, kind }, i) => {
    const last = levels[side]
    levels[side] = { x, level: x - last.x < 6 ? last.level + 1 : 0 }
    return (
      <span
        key={`${x}/${i}`}
        className={`momentum__mark momentum__mark--${side}`}
        style={{ left: percent((x + 0.5) / length), [side === 'Home' ? 'top' : 'bottom']: levels[side].level * 15 }}
      >
        {kind === 'goal' ? <BallIcon size={13} /> : <span className="card card--red" />}
      </span>
    )
  }))
}

const MostLines = 6

/** What there is to say about a minute: who was on top, and what of. Never wider than the chart, wherever it points. */
function Tip({ match, minute, place }: { match: Match; minute: MomentumMinute; place: number }) {
  const { t } = useI18n()
  const side = onTop(minute)
  const lines = [
    ...minute.marks.filter(mark => !isAmong(mark, minute)).map(mark => ({ side: mark.side, clock: mark.event.clock, what: nameOf(mark, t), who: mark.event.player })),
    ...minute.because.map(action => ({
      side: action.side,
      clock: action.clock,
      what: action.isPenalty ? `${t.analysis.types[action.type]} (${t.analysis.penalty})` : t.analysis.types[action.type],
      who: action.player,
    })),
  ]

  return (
    <div className="momentum__tip" style={{ left: percent(place), transform: `translateX(${-Math.round(place * 100)}%)` }}>
      <p>
        <strong>{minute.clock}</strong>
        {minute.net === null ? t.momentum.notSeen : side ? <><span className={`momentum__key momentum__key--${side}`} aria-hidden />{t.momentum.onTop(teamOf(match, side).shortName)}</> : t.momentum.even}
      </p>
      {lines.length > 0 && (
        <ul>
          {lines.slice(0, MostLines).map((line, i) => (
            <li key={i}>
              <span className={`momentum__key momentum__key--${line.side}`} aria-hidden />
              <span className="visually-hidden">{teamOf(match, line.side).shortName}: </span>
              <span className="momentum__when">{line.clock}</span>
              <span className="momentum__what">{line.what}{line.who && ` · ${line.who}`}</span>
            </li>
          ))}
          {lines.length > MostLines && <li>{t.momentum.more(lines.length - MostLines)}</li>}
        </ul>
      )}
      {lines.length === 0 && minute.net !== null && <p className="momentum__none">{side ? t.momentum.ballOnly : t.momentum.nothing}</p>}
    </div>
  )
}

/** Whether a goal's shot is one of the actions already. */
const isAmong = ({ side, event }: MomentumMark, { because }: MomentumMinute) =>
  because.some(action => action.type === 'Goal' && action.side === side && action.clock === event.clock)

const nameOf = ({ kind, event }: MomentumMark, t: Dictionary) =>
  kind === 'red' ? t.match.redCard : event.type === 'OwnGoal' ? t.lineups.ownGoal : t.analysis.types.Goal
