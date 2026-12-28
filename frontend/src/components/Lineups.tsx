import type { CSSProperties } from 'react'
import { useContext, useEffect, useId, useRef, useState } from 'react'
import { getExpectedLineups } from '../api/http'
import type { CoachInfo, ExpectedLineup, LineupPlayer, Match, MatchLineups, MatchRatings, NoRatingsReason, Team, TeamLineup } from '../api/types'
import { useFetch } from '../api/useFetch'
import { DataSaverContext } from '../dataSaver'
import { useI18n } from '../i18n/useI18n'
import type { Shirt } from '../lineups'
import { pitchName, pitchRows, shirtColors } from '../lineups'
import { usePlayerProfile } from '../players/usePlayerProfile'
import { bestPlayer } from '../ratings'
import { useSpoilers } from '../spoilers'
import { formatMatchDate, formatTime, isTimeSet } from '../time'
import { isCutoutPortrait, portraitKind } from './avatarFraming'
import { OwnGoalMark, PlayerAvatar, Skeleton, TeamLogo } from './common'
import { BallIcon, CloseIcon, StarIcon } from './Icons'
import { NoRatingsNote, PlayerRatingCard, RatingBadge, RatingsSource, RatingScale } from './Ratings'

interface Props {
  lineups: MatchLineups | null
  match: Match
  /** Null if the match has none. */
  ratings: MatchRatings | null
  /** Why nobody has a rating, if ratings are to be expected at all. */
  noRatings?: NoRatingsReason | null
}

interface SelectedRef {
  playerId: string
  side: 'home' | 'away'
}

interface Selected {
  player: LineupPlayer
  team: Team
  shirt: Shirt
}

function findPlayer(lineup: TeamLineup, playerId: string): LineupPlayer | undefined {
  for (const row of lineup.rows) {
    const found = row.find(p => p.id === playerId)
    if (found) return found
  }
  return lineup.bench.find(p => p.id === playerId)
}

/** Both starting elevens on a pitch (home at the top), coaches, and benches below. Clicking a player shows their match. */
export function Lineups({ lineups, match, ratings, noRatings = null }: Props) {
  const { t } = useI18n()
  const [selectedRef, setSelectedRef] = useState<SelectedRef | null>(null)

  if (!lineups) {
    // Before the announcement there is at least a guess to show.
    return match.status === 'Scheduled'
      ? <PossibleLineups match={match} />
      : <p className="detail__empty">{t.lineups.none}</p>
  }

  const shirts = shirtColors(lineups.home.shirtColor, lineups.away.shirtColor)

  const sides = [
    { side: 'home', lineup: lineups.home, team: match.homeTeam, shirt: shirts.home },
    { side: 'away', lineup: lineups.away, team: match.awayTeam, shirt: shirts.away },
  ] as const

  // Derive the active player from current lineups so minutes and stats stay live while the sheet is open.
  const selected: Selected | null = (() => {
    if (!selectedRef) return null
    const entry = sides.find(s => s.side === selectedRef.side)
    const player = entry && findPlayer(entry.lineup, selectedRef.playerId)
    return entry && player
      ? { player, team: entry.team, shirt: entry.shirt }
      : null
  })()

  const hasCoaches = Boolean(lineups.home.coach || lineups.away.coach)
  const best = bestPlayer(lineups, ratings)
  const isOver = match.status === 'Finished'
  const isRated = ratings !== null && Object.values(ratings.players).some(rating => typeof rating?.value === 'number')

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

      {best && (
        <button className="best-player" onClick={() => setSelectedRef({ playerId: best.player.id, side: best.side })}>
          <LineupAvatar player={best.player} shirt={shirts[best.side]} size={38} className="bench__shirt" />
          <span className="best-player__who">
            <span className="best-player__title"><StarIcon size={12} filled />{t.ratings.best}</span>
            <span className="best-player__name">{best.player.name}</span>
          </span>
          <RatingBadge value={best.value} className="rating--large" />
        </button>
      )}

      {noRatings && <NoRatingsNote reason={noRatings} isOver={isOver} />}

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
                    rating={ratings?.players[player.id]?.value}
                    isBest={best?.player.id === player.id}
                    onSelect={() => setSelectedRef({ playerId: player.id, side })}
                  />
                ))}
              </div>
            ))}
          </div>
        ))}
      </div>
      {isRated && (
        <>
          <RatingScale />
          <RatingsSource ratings={ratings} />
        </>
      )}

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
            bestId={best?.player.id}
            onSelect={player => setSelectedRef({ playerId: player.id, side })}
          />
        ))}
      </div>

      {selected && (
        <PlayerSheet
          {...selected}
          ratings={ratings}
          noRatings={noRatings}
          isOver={isOver}
          isBest={best?.player.id === selected.player.id}
          leagueCode={match.leagueCode}
          onClose={() => setSelectedRef(null)}
        />
      )}
    </section>
  )
}

function LineupAvatar({ player, shirt, size, className }: { player: LineupPlayer; shirt: Shirt; size?: number; className: string }) {
  const isSaving = useContext(DataSaverContext)
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  const hasPhoto = Boolean(player.photoUrl && failedUrl !== player.photoUrl && !isSaving)
  const kind = portraitKind(player.photoUrl)
  const cutout = isCutoutPortrait(kind)
  const sizeStyle = size ? ({ '--shirt-size': `${size}px` } as CSSProperties) : undefined

  if (hasPhoto) {
    return (
      <span
        className={`${className} ${className}--photo`}
        style={{ ...sizeStyle, borderColor: shirt.fill }}
      >
        <span className={cutout ? 'lineup-photo-clip lineup-photo-clip--cutout' : 'lineup-photo-clip'}>
          <img
            className={`avatar__img avatar__img--${kind}`}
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
    <span className={className} style={{ ...sizeStyle, background: shirt.fill, color: shirt.text }}>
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
      <PlayerAvatar photoUrl={coach.photoUrl} name={coach.name} size={40} />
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
  const { isHidden } = useSpoilers()
  const openPlayer = usePlayerProfile()
  const expected = useFetch(`expected-lineups/${match.leagueCode}/${match.id}`, signal => getExpectedLineups(match.leagueCode, match.id, signal))
  const announcedLater = <p className="detail__empty">{t.lineups.announcedLater(isTimeSet(match) ? formatTime(match.kickoff) : null)}</p>

  if (expected.loading) return <Skeleton rows={8} height={26} />
  const { home, away } = expected.data ?? { home: null, away: null }
  if (!home && !away) return announcedLater

  const shirts = shirtColors(home?.lineup.shirtColor ?? null, away?.lineup.shirtColor ?? null)
  const sides = [
    { side: 'home', expected: home, team: match.homeTeam, shirt: shirts.home },
    { side: 'away', expected: away, team: match.awayTeam, shirt: shirts.away },
  ] as const
  const source = ({ basedOn }: ExpectedLineup) => t.lineups.basedOn(
    `${basedOn.homeTeam.shortName} ${basedOn.score && !isHidden(basedOn) ? `${basedOn.score.home}-${basedOn.score.away}` : '-'} ${basedOn.awayTeam.shortName}`,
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

function PitchPlayer({ player, shirt, rating, isBest = false, onSelect }: {
  player: LineupPlayer
  shirt: Shirt
  rating?: number | null
  isBest?: boolean
  onSelect: () => void
}) {
  return (
    <button className={isBest ? 'player player--best' : 'player'} onClick={onSelect} title={player.jersey ? `#${player.jersey} ${player.name}` : player.name}>
      <span className="player__token">
        <LineupAvatar player={player} shirt={shirt} className="player__shirt" />
        <PlayerMarks player={player} className="player__marks" />
      </span>
      <span className="player__name">{pitchName(player)}</span>
      {typeof rating === 'number' && <RatingBadge value={rating} best={isBest} />}
      {player.wentOffAt && <span className="player__off"><span aria-hidden>▼</span> {player.wentOffAt}</span>}
    </button>
  )
}

function Bench({ lineup, team, shirt, ratings, bestId, onSelect }: {
  lineup: TeamLineup
  team: Team
  shirt: Shirt
  ratings: MatchRatings | null
  bestId: string | undefined
  onSelect: (player: LineupPlayer) => void
}) {
  const { t } = useI18n()

  return (
    <div className="bench">
      <h4 className="bench__team">{team.name}</h4>
      <ul aria-label={t.lineups.substitutesOf(team.name)}>
      {lineup.bench.map(player => ({ player, rating: ratings?.players[player.id]?.value })).map(({ player, rating }) => (
        <li key={player.id}>
          <button className={player.cameOnAt ? 'bench__player' : 'bench__player bench__player--unused'} onClick={() => onSelect(player)}>
            <LineupAvatar player={player} shirt={shirt} size={34} className="bench__shirt" />
            <span className="bench__name">
              {player.shortName}
              <PlayerMarks player={player} />
            </span>
            {player.cameOnAt && <span className="bench__on"><span aria-hidden>▲</span> {player.cameOnAt}</span>}
            {typeof rating === 'number' && <RatingBadge value={rating} best={bestId === player.id} />}
          </button>
        </li>
      ))}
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

/** Build formatted stat rows combining core match counts and Opta metrics when present. */
function playerStatRows(player: LineupPlayer, t: ReturnType<typeof useI18n>['t']): [string, string | number][] {
  const s = player.stats
  const isGk = player.position === 'Goalkeeper'
  const rows: [string, string | number][] = []
  const labels = t.lineups.stats

  // Always known, and what everybody looks for first; the rest only if there is something to tell.
  rows.push([labels.goals, s.goals], [labels.assists, s.assists])
  if (s.expectedGoals !== null && s.expectedGoals !== undefined && s.expectedGoals > 0) {
    rows.push([labels.expectedGoals, s.expectedGoals.toFixed(2)])
  }
  if (s.expectedAssists !== null && s.expectedAssists !== undefined && s.expectedAssists > 0) {
    rows.push([labels.expectedAssists, s.expectedAssists.toFixed(2)])
  }
  if (s.shots > 0) rows.push([labels.shots, s.shots])
  if (s.shotsOnTarget > 0) rows.push([labels.shotsOnTarget, s.shotsOnTarget])
  if (s.bigChancesMissed && s.bigChancesMissed > 0) rows.push([labels.bigChancesMissed, s.bigChancesMissed])

  if (s.totalPasses && s.totalPasses > 0 && s.accuratePasses !== null && s.accuratePasses !== undefined) {
    const pct = Math.round((s.accuratePasses / s.totalPasses) * 100)
    rows.push([labels.passes, `${s.accuratePasses}/${s.totalPasses} (${pct}%)`])
  }
  if (s.keyPasses && s.keyPasses > 0) rows.push([labels.keyPasses, s.keyPasses])
  if (s.bigChancesCreated && s.bigChancesCreated > 0) rows.push([labels.bigChancesCreated, s.bigChancesCreated])
  if (s.totalDribbles && s.totalDribbles > 0 && s.successfulDribbles !== null && s.successfulDribbles !== undefined) {
    rows.push([labels.dribbles, `${s.successfulDribbles}/${s.totalDribbles}`])
  }

  if (isGk || s.saves > 0) rows.push([labels.saves, s.saves])
  if (s.bigChanceSaves && s.bigChanceSaves > 0) rows.push([labels.bigChanceSaves, s.bigChanceSaves])
  if (s.penaltiesSaved && s.penaltiesSaved > 0) rows.push([labels.penaltiesSaved, s.penaltiesSaved])
  if (s.goalsPrevented !== null && s.goalsPrevented !== undefined && isGk) {
    rows.push([labels.goalsPrevented, `${s.goalsPrevented >= 0 ? '+' : ''}${s.goalsPrevented.toFixed(2)}`])
  }
  if (s.goalsConceded > 0) rows.push([labels.goalsConceded, s.goalsConceded])

  if (s.tacklesWon && s.tacklesWon > 0) {
    rows.push([labels.tackles, s.totalTackles && s.totalTackles > s.tacklesWon ? `${s.tacklesWon}/${s.totalTackles}` : s.tacklesWon])
  } else if ((s.tacklesWon === null || s.tacklesWon === undefined) && s.totalTackles) {
    // How many of them were won isn't known.
    rows.push([labels.allTackles, s.totalTackles])
  }
  if (s.interceptions && s.interceptions > 0) rows.push([labels.interceptions, s.interceptions])
  if (s.clearances && s.clearances > 0) rows.push([labels.clearances, s.clearances])
  if (s.blockedShots && s.blockedShots > 0) rows.push([labels.blockedShots, s.blockedShots])
  if (s.ballRecoveries && s.ballRecoveries > 0) rows.push([labels.ballRecoveries, s.ballRecoveries])
  if (s.duelsWon !== null && s.duelsWon !== undefined && s.duelsLost !== null && s.duelsLost !== undefined && s.duelsWon + s.duelsLost > 0) {
    rows.push([labels.duelsWon, `${s.duelsWon}/${s.duelsWon + s.duelsLost}`])
  }

  if (s.foulsCommitted > 0) rows.push([labels.foulsCommitted, s.foulsCommitted])
  if (s.foulsSuffered > 0) rows.push([labels.foulsSuffered, s.foulsSuffered])
  if (s.offsides > 0) rows.push([labels.offsides, s.offsides])
  if (s.yellowCards > 0) rows.push([labels.yellowCards, s.yellowCards])
  if (s.redCards > 0) rows.push([labels.redCards, s.redCards])
  if (s.ownGoals > 0) rows.push([labels.ownGoals, s.ownGoals])

  return rows
}

/** One player's match: minutes and statistics. A modal dialog: Esc or a click outside closes it. */
function PlayerSheet({ player, team, shirt, ratings, noRatings, isOver, isBest, leagueCode, onClose }: Selected & {
  ratings: MatchRatings | null
  noRatings: NoRatingsReason | null
  isOver: boolean
  isBest: boolean
  leagueCode: string
  onClose: () => void
}) {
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
  const rows = playerStatRows(player, t)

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
          <LineupAvatar player={player} shirt={shirt} size={52} className="bench__shirt" />
          <div className="sheet__who">
            <h2 id={titleId}>{player.name}</h2>
            <span>{[team.name, player.position && t.positions[player.position]].filter(Boolean).join(' · ')}</span>
          </div>
          <button className="sheet__close" onClick={() => dialogRef.current?.close()} aria-label={t.common.close}><CloseIcon size={16} /></button>
        </header>

        {played ? (
          <>
            <div className="sheet__summary">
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

            {(ratings || noRatings) && (
              <PlayerRatingCard
                ratings={ratings}
                rating={ratings?.players[player.id]}
                isBest={isBest}
                minutes={player.minutesPlayed}
                reason={noRatings}
                isOver={isOver}
              />
            )}

            <dl className="sheet__stats">
              {rows.map(([label, value]) => (
                <div key={label}>
                  <dt>{label}</dt>
                  <dd>{value}</dd>
                </div>
              ))}
            </dl>
            {player.statsSource && <p className="ratings-source">{t.ratings.statsSource(t.ratings.sources[player.statsSource])}</p>}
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
