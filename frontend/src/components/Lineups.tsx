import { useEffect, useId, useRef, useState } from 'react'
import { getExpectedLineups } from '../api/http'
import type { CoachInfo, ExpectedLineup, LineupPlayer, Match, MatchLineups, PlayerStats, Team, TeamLineup } from '../api/types'
import { useFetch } from '../api/useFetch'
import { useI18n } from '../i18n/useI18n'
import type { Shirt } from '../lineups'
import { pitchName, pitchRows, shirtColors } from '../lineups'
import { usePlayerProfile } from '../players/usePlayerProfile'
import { calculatePlayerRating, formatRating, ratingTier } from '../rating'
import { formatMatchDate, formatTime } from '../time'
import { OwnGoalMark, PlayerAvatar, Skeleton, TeamLogo } from './common'
import { BallIcon, CloseIcon, StarIcon } from './Icons'

interface Props {
  lineups: MatchLineups | null
  match: Match
}

interface SelectedRef {
  playerId: string
  side: 'home' | 'away'
}

interface Selected {
  player: LineupPlayer
  team: Team
  shirt: Shirt
  rating: number | null
  isMotm: boolean
}

function findPlayer(lineup: TeamLineup, playerId: string): LineupPlayer | undefined {
  for (const row of lineup.rows) {
    const found = row.find(p => p.id === playerId)
    if (found) return found
  }
  return lineup.bench.find(p => p.id === playerId)
}

function RatingBadge({ rating, isMotm = false, className }: { rating: number; isMotm?: boolean; className?: string }) {
  const { t } = useI18n()
  const tier = ratingTier(rating)
  const title = isMotm ? `${t.lineups.manOfTheMatch} · ${t.lineups.rating} ${formatRating(rating)}` : `${t.lineups.rating} ${formatRating(rating)}`
  return (
    <span className={['rating-pill', `rating-pill--${tier}`, className].filter(Boolean).join(' ')} title={title}>
      {isMotm && <StarIcon filled size={9} className="rating-pill__star" />}
      {formatRating(rating)}
    </span>
  )
}

/** Both starting elevens on a pitch (home at the top), coaches, and benches below. Clicking a player shows their match. */
export function Lineups({ lineups, match }: Props) {
  const { t } = useI18n()
  const [selectedRef, setSelectedRef] = useState<SelectedRef | null>(null)

  if (!lineups) {
    // Before the announcement there is at least a guess to show.
    return match.status === 'Scheduled'
      ? <PossibleLineups match={match} />
      : <p className="detail__empty">{t.lineups.none}</p>
  }

  const shirts = shirtColors(lineups.home.shirtColor, lineups.away.shirtColor)
  const matchStarted = match.status !== 'Scheduled'
  const homeGoals = match.score?.home ?? 0
  const awayGoals = match.score?.away ?? 0

  const sides = [
    { side: 'home', lineup: lineups.home, team: match.homeTeam, shirt: shirts.home, teamGoals: homeGoals, opponentGoals: awayGoals },
    { side: 'away', lineup: lineups.away, team: match.awayTeam, shirt: shirts.away, teamGoals: awayGoals, opponentGoals: homeGoals },
  ] as const

  // Precompute match ratings for every played player and find MOTM on finished matches.
  const ratings = new Map<string, number>()
  let motmId: string | null = null
  let bestRating = -1

  for (const entry of sides) {
    const context = { teamGoals: entry.teamGoals, opponentGoals: entry.opponentGoals, matchStarted }
    const allPlayers = [...entry.lineup.rows.flat(), ...entry.lineup.bench]
    for (const p of allPlayers) {
      const value = calculatePlayerRating(p, context)
      if (value !== null) {
        ratings.set(p.id, value)
        if (match.status === 'Finished' && value > bestRating) {
          bestRating = value
          motmId = p.id
        }
      }
    }
  }

  // Derive the active player from current lineups so minutes and stats stay live while the sheet is open.
  const selected: Selected | null = (() => {
    if (!selectedRef) return null
    const entry = sides.find(s => s.side === selectedRef.side)
    const player = entry && findPlayer(entry.lineup, selectedRef.playerId)
    return entry && player
      ? { player, team: entry.team, shirt: entry.shirt, rating: ratings.get(player.id) ?? null, isMotm: player.id === motmId }
      : null
  })()

  const hasCoaches = Boolean(lineups.home.coach || lineups.away.coach)

  return (
    <section aria-label={t.lineups.title}>
      <div className="pitch-header">
        <div className="pitch-header__side">
          <TeamLogo team={match.homeTeam} size={22} />
          <span className="pitch-header__name">{match.homeTeam.shortName}</span>
          <span className="pitch-header__formation">{lineups.home.formation}</span>
        </div>
        <div className="pitch-header__side pitch-header__side--away">
          <span className="pitch-header__formation">{lineups.away.formation}</span>
          <span className="pitch-header__name">{match.awayTeam.shortName}</span>
          <TeamLogo team={match.awayTeam} size={22} />
        </div>
      </div>

      <div className="pitch">
        {sides.map(({ side, lineup, team, shirt }) => (
          <div key={side} className={`pitch__half pitch__half--${side}`} aria-label={t.lineups.startingEleven(team.name)}>
            <span className={`pitch__box pitch__box--${side}`} aria-hidden />
            <span className="pitch__team">{team.shortName} · {lineup.formation}</span>
            {pitchRows(lineup, side).map((row, i) => (
              <div key={i} className="pitch__row">
                {row.map(player => (
                  <PitchPlayer
                    key={player.id}
                    player={player}
                    shirt={shirt}
                    rating={ratings.get(player.id) ?? null}
                    isMotm={player.id === motmId}
                    onSelect={() => setSelectedRef({ playerId: player.id, side })}
                  />
                ))}
              </div>
            ))}
          </div>
        ))}
      </div>

      {hasCoaches && (
        <div className="lineup-coaches-wrap">
          <h3 className="detail__heading">{t.lineups.managers}</h3>
          <div className="lineup-coaches">
            <CoachCard coach={lineups.home.coach ?? null} team={match.homeTeam} />
            <CoachCard coach={lineups.away.coach ?? null} team={match.awayTeam} />
          </div>
        </div>
      )}

      <h3 className="detail__heading">{t.lineups.substitutes}</h3>
      <div className="benches">
        {sides.map(({ side, lineup, team, shirt }) => (
          <Bench
            key={side}
            lineup={lineup}
            team={team}
            shirt={shirt}
            ratings={ratings}
            motmId={motmId}
            onSelect={player => setSelectedRef({ playerId: player.id, side })}
          />
        ))}
      </div>

      {selected && <PlayerSheet {...selected} leagueCode={match.leagueCode} onClose={() => setSelectedRef(null)} />}
    </section>
  )
}

function LineupAvatar({ player, shirt, size, className }: { player: LineupPlayer; shirt: Shirt; size: number; className: string }) {
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  const hasPhoto = Boolean(player.photoUrl && failedUrl !== player.photoUrl)

  if (hasPhoto) {
    return (
      <span
        className={`${className} ${className}--photo`}
        style={{ width: size, height: size, borderColor: shirt.fill, background: '#171a21' }}
      >
        <span className="lineup-photo-clip">
          <img
            className="avatar__img"
            src={player.photoUrl!}
            alt=""
            loading="lazy"
            referrerPolicy="no-referrer"
            onError={() => setFailedUrl(player.photoUrl ?? null)}
          />
        </span>
      </span>
    )
  }

  return (
    <span className={className} style={{ width: size, height: size, background: shirt.fill, color: shirt.text }}>
      {player.jersey ?? ''}
    </span>
  )
}

function CoachCard({ coach, team }: { coach: CoachInfo | null; team: Team }) {
  const { t } = useI18n()
  if (!coach) {
    return (
      <div className="coach-card coach-card--empty">
        <TeamLogo team={team} size={18} />
        <span className="coach-card__team">{team.shortName}</span>
      </div>
    )
  }

  return (
    <div className="coach-card">
      <PlayerAvatar photoUrl={coach.photoUrl} name={coach.name} size={24} />
      <div className="coach-card__text">
        <span className="coach-card__name">{coach.name}</span>
        <span className="coach-card__meta">
          {[team.shortName, coach.age ? t.squad.age(coach.age) : null].filter(Boolean).join(' · ')}
        </span>
      </div>
    </div>
  )
}

/**
 * How the teams may line up, for a match still waiting for its line-ups: each team as it started its last match.
 * Titled "Possible line-ups" and drawn with a dashed outline; hovering a team's name says which match it is from.
 * A player leads straight to their profile, as there is no match of theirs to show yet.
 */
function PossibleLineups({ match }: { match: Match }) {
  const { t } = useI18n()
  const openPlayer = usePlayerProfile()
  const expected = useFetch(`expected-lineups/${match.leagueCode}/${match.id}`, () => getExpectedLineups(match.leagueCode, match.id))
  const announcedLater = <p className="detail__empty">{t.lineups.announcedLater(formatTime(match.kickoff))}</p>

  if (expected.loading) return <Skeleton rows={8} height={26} />
  const { home, away } = expected.data ?? { home: null, away: null }
  if (!home && !away) return announcedLater

  const shirts = shirtColors(home?.lineup.shirtColor ?? null, away?.lineup.shirtColor ?? null)
  const sides = [
    { side: 'home', expected: home, team: match.homeTeam, shirt: shirts.home },
    { side: 'away', expected: away, team: match.awayTeam, shirt: shirts.away },
  ] as const
  const source = ({ basedOn }: ExpectedLineup) => t.lineups.basedOn(
    `${basedOn.homeTeam.shortName} ${basedOn.score ? `${basedOn.score.home}-${basedOn.score.away}` : '-'} ${basedOn.awayTeam.shortName}`,
    formatMatchDate(basedOn.kickoff, t))

  return (
    <section aria-label={t.lineups.possible}>
      <h3 className="detail__heading possible">{t.lineups.possible}</h3>

      <div className={home && away ? 'pitch pitch--possible' : 'pitch pitch--possible pitch--single'}>
        {sides.map(({ side, expected: known, team, shirt }) => known && (
          <div key={side} className={`pitch__half pitch__half--${side}`} aria-label={t.lineups.startingEleven(team.name)}>
            <span className={`pitch__box pitch__box--${side}`} aria-hidden />
            <span className="pitch__team" title={source(known)}>{team.shortName} · {known.lineup.formation}</span>
            {pitchRows(known.lineup, side).map((row, i) => (
              <div key={i} className="pitch__row">
                {row.map(player => (
                  <PitchPlayer
                    key={player.id}
                    player={player}
                    shirt={shirt}
                    rating={null}
                    isMotm={false}
                    onSelect={() => openPlayer({ leagueCode: match.leagueCode, playerId: player.id, name: player.name })}
                  />
                ))}
              </div>
            ))}
          </div>
        ))}
      </div>
    </section>
  )
}

function PitchPlayer({ player, shirt, rating, isMotm, onSelect }: {
  player: LineupPlayer
  shirt: Shirt
  rating: number | null
  isMotm: boolean
  onSelect: () => void
}) {
  return (
    <button className="player" onClick={onSelect} title={player.jersey ? `#${player.jersey} ${player.name}` : player.name}>
      <span className="player__token">
        <LineupAvatar player={player} shirt={shirt} size={34} className="player__shirt" />
        <PlayerMarks player={player} className="player__marks" />
        {rating !== null && <RatingBadge rating={rating} isMotm={isMotm} className="player__rating" />}
      </span>
      <span className="player__name">{pitchName(player)}</span>
      {player.wentOffAt && <span className="player__off"><span aria-hidden>▼</span> {player.wentOffAt}</span>}
    </button>
  )
}

function Bench({ lineup, team, shirt, ratings, motmId, onSelect }: {
  lineup: TeamLineup
  team: Team
  shirt: Shirt
  ratings: ReadonlyMap<string, number>
  motmId: string | null
  onSelect: (player: LineupPlayer) => void
}) {
  const { t } = useI18n()

  return (
    <div className="bench">
      <h4 className="bench__team">{team.name}</h4>
      <ul aria-label={t.lineups.substitutesOf(team.name)}>
      {lineup.bench.map(player => {
        const rating = ratings.get(player.id) ?? null
        return (
          <li key={player.id}>
            <button className={player.cameOnAt ? 'bench__player' : 'bench__player bench__player--unused'} onClick={() => onSelect(player)}>
              <LineupAvatar player={player} shirt={shirt} size={24} className="bench__shirt" />
              <span className="bench__name">
                {player.shortName}
                <PlayerMarks player={player} />
              </span>
              {rating !== null && <RatingBadge rating={rating} isMotm={player.id === motmId} />}
              {player.cameOnAt && <span className="bench__on"><span aria-hidden>▲</span> {player.cameOnAt}</span>}
            </button>
          </li>
        )
      })}
      </ul>
    </div>
  )
}

/** Goals, assists and cards next to a player. */
function PlayerMarks({ player, className }: { player: LineupPlayer; className?: string }) {
  const { t } = useI18n()
  const { goals, assists, ownGoals, yellowCards, redCards } = player.stats
  if (goals + assists + ownGoals + yellowCards + redCards === 0) return null

  return (
    <span className={className ? `marks ${className}` : 'marks'}>
      {goals > 0 && <span className="marks__goal" role="img" aria-label={t.lineups.goals(goals)}><BallIcon size={11} />{goals > 1 ? goals : ''}</span>}
      {assists > 0 && (
        <span className="assist-badge" role="img" aria-label={t.lineups.assists(assists)} title={t.match.assist}>
          A{assists > 1 ? assists : ''}
        </span>
      )}
      {ownGoals > 0 && <OwnGoalMark compact count={ownGoals} />}
      {yellowCards > 0 && redCards === 0 && <span className="card card--yellow" role="img" aria-label={t.match.yellowCard} />}
      {redCards > 0 && <span className="card card--red" role="img" aria-label={t.match.redCard} />}
    </span>
  )
}

/** The order the numbers are listed in. */
const statKeys: (keyof PlayerStats)[] = [
  'goals', 'assists', 'shots', 'shotsOnTarget', 'saves', 'goalsConceded',
  'foulsCommitted', 'foulsSuffered', 'offsides', 'yellowCards', 'redCards', 'ownGoals',
]

/** One player's match: rating, minutes and statistics. A modal dialog: Esc or a click outside closes it. */
function PlayerSheet({ player, team, shirt, rating, isMotm, leagueCode, onClose }: Selected & { leagueCode: string; onClose: () => void }) {
  const { t } = useI18n()
  const titleId = useId()
  const dialogRef = useRef<HTMLDialogElement>(null)
  const backdropDown = useRef(false)
  const openPlayer = usePlayerProfile()

  useEffect(() => {
    const dialog = dialogRef.current
    if (dialog && !dialog.open) dialog.showModal()
  }, [])

  const played = player.minutesPlayed !== null
  // Goalkeepers' numbers mean nothing for outfield players and the other way round; zeros of the rest stay out too.
  const stats = statKeys.filter(key => player.stats[key] > 0 || (key === 'saves' && player.position === 'Goalkeeper'))

  return (
    <dialog
      ref={dialogRef}
      className="sheet"
      aria-labelledby={titleId}
      onClose={onClose}
      onPointerDown={e => { backdropDown.current = e.target === e.currentTarget }}
      onClick={e => {
        if (backdropDown.current && e.target === e.currentTarget) dialogRef.current?.close()
        backdropDown.current = false
      }}
    >
      <div className="sheet__body">
        <header className="sheet__top">
          <LineupAvatar player={player} shirt={shirt} size={32} className="bench__shirt" />
          <div className="sheet__who">
            <h2 id={titleId}>{player.name}</h2>
            <span>{[team.name, player.position && t.positions[player.position]].filter(Boolean).join(' · ')}</span>
          </div>
          <button className="sheet__close" onClick={() => dialogRef.current?.close()} aria-label={t.common.close}><CloseIcon size={16} /></button>
        </header>

        {played ? (
          <>
            <div className={rating !== null ? 'sheet__summary sheet__summary-grid' : 'sheet__summary'}>
              {rating !== null && (
                <div className="sheet__summary-cell">
                  <RatingBadge rating={rating} isMotm={isMotm} className="rating-pill--large" />
                  <span className="sheet__label">{isMotm ? t.lineups.manOfTheMatch : t.lineups.rating}</span>
                </div>
              )}
              <div className="sheet__summary-cell">
                <span className="sheet__value">{player.minutesPlayed}'</span>
                <span className="sheet__label">
                  {[
                    t.lineups.minutesPlayed,
                    player.cameOnAt && t.lineups.on(player.cameOnAt),
                    player.wentOffAt && t.lineups.off(player.wentOffAt),
                    player.sentOffAt && t.lineups.sentOff(player.sentOffAt),
                  ].filter(Boolean).join(' · ')}
                </span>
              </div>
            </div>

            {stats.length > 0 ? (
              <dl className="sheet__stats">
                {stats.map(key => (
                  <div key={key}>
                    <dt>{t.lineups.stats[key]}</dt>
                    <dd>{player.stats[key]}</dd>
                  </div>
                ))}
              </dl>
            ) : (
              <p className="sheet__empty">{t.lineups.nothingRecorded}</p>
            )}
          </>
        ) : (
          <p className="sheet__empty">{player.position ? t.lineups.notStarted : t.lineups.notPlayed}</p>
        )}

        <button
          className="more"
          onClick={() => {
            dialogRef.current?.close()
            openPlayer({ leagueCode, playerId: player.id, name: player.name })
          }}
        >
          {t.lineups.openProfile}
        </button>
      </div>
    </dialog>
  )
}
