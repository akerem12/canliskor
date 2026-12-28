import type { PointerEvent } from 'react'
import { useState } from 'react'
import type { Match, MatchDetail, MatchRatings, NoRatingsReason, PlayerRating, RatingPoint } from '../api/types'
import { useI18n } from '../i18n/useI18n'
import { usePlayerProfile } from '../players/usePlayerProfile'
import { FewestMinutes, RatingBands, bestPlayer, formatRating, formatRatingPart, historyChart, pointAt, ratingBand } from '../ratings'
import { formatTime } from '../time'
import { PlayerAvatar, TeamLogo } from './common'
import { StarIcon } from './Icons'

const bandClass = (value: number) => `rating--${String(ratingBand(value)).replace('.', '')}`

/** A player's rating as a coloured number. The star marks the man of the match. */
export function RatingBadge({ value, best = false, className }: { value: number; best?: boolean; className?: string }) {
  const { t } = useI18n()
  const text = formatRating(value, t.locale)
  return (
    <span className={`rating ${bandClass(value)}${className ? ` ${className}` : ''}`}>
      <span className="visually-hidden">{best ? `${t.ratings.best}, ` : ''}{t.ratings.label(text)}</span>
      {best && <StarIcon size={9} filled />}
      <span aria-hidden>{text}</span>
    </span>
  )
}

/**
 * Whose ratings these are, how old, and whether they may still change.
 * @param one Said of a single player's rating, next to it.
 */
export function RatingsSource({ ratings, one = false }: { ratings: MatchRatings; one?: boolean }) {
  const { t } = useI18n()
  const name = sourceName(ratings, t)
  return (
    <p className="ratings-source">
      {[
        one ? t.ratings.source(name) : t.ratings.sourceOfAll(name),
        ...(ratings.version ? [t.ratings.experimental] : []),
        ratings.isFinal ? t.ratings.final : t.ratings.provisional,
        t.common.updated(formatTime(ratings.updatedUtc)),
      ].join(' · ')}
    </p>
  )
}

/** Which colour stands for which ratings. */
export function RatingScale() {
  const { t } = useI18n()
  const lowest = RatingBands.length - 1
  return (
    <ul className="rating-scale" aria-label={t.ratings.scale}>
      {RatingBands.map((from, i) => (
        <li key={from} className={`rating ${bandClass(from)}`}>
          {i === lowest ? `<${formatRating(RatingBands[lowest - 1], t.locale)}` : `${formatRating(from, t.locale)}+`}
        </li>
      ))}
    </ul>
  )
}

/** Why nobody has a rating, in words that say whether waiting is of any use. */
const reasonText = (reason: NoRatingsReason, isOver: boolean, t: ReturnType<typeof useI18n>['t']) =>
  reason === 'NoStatistics' && !isOver ? t.ratings.missing.NotYet : t.ratings.missing[reason]

export function NoRatingsNote({ reason, isOver }: { reason: NoRatingsReason; isOver: boolean }) {
  const { t } = useI18n()
  return <p className="no-ratings" role="status"><StarIcon size={14} />{reasonText(reason, isOver, t)}</p>
}

/** Man of the match in the overview: who, for whom, and with what rating. Leads to their profile. Nothing while there is none. */
export function BestPlayerCard({ detail, match }: { detail: MatchDetail; match: Match }) {
  const { t } = useI18n()
  const openPlayer = usePlayerProfile()
  const best = detail.lineups && bestPlayer(detail.lineups, detail.ratings)
  if (!best || !detail.ratings) return null

  const team = best.side === 'home' ? match.homeTeam : match.awayTeam
  return (
    <section className="overview__card" aria-label={t.ratings.best}>
      <button
        className="motm"
        onClick={() => openPlayer({ leagueCode: match.leagueCode, playerId: best.player.id, name: best.player.name })}
      >
        <PlayerAvatar photoUrl={best.player.photoUrl} name={best.player.name} size={56} />
        <span className="motm__who">
          <span className="best-player__title"><StarIcon size={13} filled />{t.ratings.best}</span>
          <span className="motm__name">{best.player.name}</span>
          <span className="motm__team"><TeamLogo team={team} size={16} />{team.name}</span>
        </span>
        <RatingBadge value={best.value} className="rating--large" />
      </button>
      <RatingsSource ratings={detail.ratings} one />
    </section>
  )
}

const sourceName = (ratings: MatchRatings, t: ReturnType<typeof useI18n>['t']) =>
  ratings.version ? `${t.ratings.sources[ratings.source]} v${ratings.version}` : t.ratings.sources[ratings.source]

/**
 * One player's rating in their sheet: the number, whose it is, how it moved and, for our own, what it is made of. Without
 * a number, why.
 * @param reason Why nobody in the match has one, if nobody has.
 */
export function PlayerRatingCard({ ratings, rating, isBest, minutes = null, reason = null, isOver = false }: {
  ratings: MatchRatings | null
  rating: PlayerRating | undefined
  isBest: boolean
  minutes?: number | null
  reason?: NoRatingsReason | null
  isOver?: boolean
}) {
  const { t } = useI18n()
  const value = rating?.value ?? null
  const parts = rating?.parts ?? []
  const isOwn = ratings !== null && ratings.version !== null
  const whyNot = () => {
    if (reason) return reasonText(reason, isOver, t)
    if (!isOwn) return t.ratings.none
    return minutes !== null && minutes < FewestMinutes ? t.ratings.tooShort : t.ratings.notEnough
  }

  return (
    <section className="rating-card" aria-label={t.ratings.title}>
      <div className="rating-card__top">
        <h3>{t.ratings.title}{isBest && <span className="rating-card__best"><StarIcon size={12} filled />{t.ratings.best}</span>}</h3>
        {value !== null && <RatingBadge value={value} className="rating--large" />}
      </div>

      {value === null && <p className="rating-card__note">{whyNot()}</p>}
      {rating && value !== null && <RatingHistory history={rating.history} />}

      {parts.length > 0 && (
        <>
          <h4>{value === null ? t.ratings.eventsOnly : t.ratings.madeOf}</h4>
          <dl className="rating-card__parts">
            {value !== null && <div><dt>{t.ratings.start}</dt><dd>{formatRating(6, t.locale)}</dd></div>}
            {parts.map(part => (
              <div key={part.kind}>
                <dt>{t.ratings.parts[part.kind]}</dt>
                <dd>{formatRatingPart(part.value, t.locale)}</dd>
              </div>
            ))}
          </dl>
        </>
      )}

      {ratings && value !== null && (
        <>
          <RatingsSource ratings={ratings} one />
          <p className="rating-card__note">{isOwn ? t.ratings.ownNote : t.ratings.foreignNote(t.ratings.sources[ratings.source])}</p>
        </>
      )}
    </section>
  )
}

const ChartWidth = 300
const ChartHeight = 44

/** The rating over the match. Pointing at the line, or touching it, tells what it was then; the same as text for screen readers. */
function RatingHistory({ history }: { history: RatingPoint[] }) {
  const { t } = useI18n()
  const [pointedAt, setPointedAt] = useState<number | null>(null)
  const chart = historyChart(history, ChartWidth, ChartHeight)
  if (!chart) return null

  const last = chart.points[chart.points.length - 1]
  const shown = pointedAt === null ? last : pointAt(chart, pointedAt)
  const describe = (minute: number, value: number) => `${minute}' ${formatRating(value, t.locale)}`
  const follow = (e: PointerEvent<SVGSVGElement>) => {
    const box = e.currentTarget.getBoundingClientRect()
    setPointedAt(((e.clientX - box.left) / box.width) * (ChartWidth + 12) - 6)
  }

  return (
    <figure className="rating-history">
      <figcaption>
        <span>{t.ratings.history}</span>
        <span className="rating-history__now" aria-hidden>{describe(shown.minute, shown.value)}</span>
      </figcaption>
      <svg
        viewBox={`-6 -8 ${ChartWidth + 12} ${ChartHeight + 28}`}
        role="img"
        aria-label={history.map(([minute, value]) => describe(minute, value)).join(', ')}
        onPointerMove={follow}
        onPointerDown={follow}
        onPointerLeave={() => setPointedAt(null)}
      >
        <line className="rating-history__axis" x1={0} x2={ChartWidth} y1={ChartHeight + 6} y2={ChartHeight + 6} />
        {chart.ticks.map(({ minute, x }) => (
          <text key={minute} x={x} y={ChartHeight + 18} textAnchor={x === 0 ? 'start' : x === ChartWidth ? 'end' : 'middle'}>{minute}'</text>
        ))}
        {pointedAt !== null && <line className="rating-history__pointer" x1={shown.x} x2={shown.x} y1={-6} y2={ChartHeight + 6} />}
        <path d={chart.path} />
        <circle cx={shown.x} cy={shown.y} r={4.5} />
      </svg>
    </figure>
  )
}
