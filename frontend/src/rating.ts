import type { LineupPlayer } from './api/types'

export type RatingTier = 'elite' | 'great' | 'very-good' | 'good' | 'average' | 'below' | 'poor'

export interface RatingContext {
  teamGoals: number
  opponentGoals: number
  matchStarted: boolean
}

/**
 * Exact rating color tier thresholds:
 * 9.0+ dark blue | 8.0+ light blue | 7.5+ dark green | 7.0+ green | 6.5+ yellow | 6.0+ orange | <6.0 red
 */
export function ratingTier(rating: number): RatingTier {
  if (rating >= 9.0) return 'elite'
  if (rating >= 8.0) return 'great'
  if (rating >= 7.5) return 'very-good'
  if (rating >= 7.0) return 'good'
  if (rating >= 6.5) return 'average'
  if (rating >= 6.0) return 'below'
  return 'poor'
}

export const formatRating = (rating: number): string => rating.toFixed(1)

const clamp = (value: number, min: number, max: number) => Math.min(max, Math.max(min, value))

/**
 * Position-aware match rating engine using all available per-player match telemetry.
 * Every player starts at **6.5**. Unplayed players or matches not yet started return `null`.
 */
export function calculatePlayerRating(player: LineupPlayer, context: RatingContext): number | null {
  if (!context.matchStarted || player.minutesPlayed === null || player.minutesPlayed <= 0) {
    return null
  }

  const s = player.stats
  const isGk = player.position === 'Goalkeeper'
  const isDef = player.position === 'Defender'
  const isMid = player.position === 'Midfielder'

  // Every player starts at 6.5.
  let delta = 0

  // Goals (with diminishing marginal weight for braces/hat-tricks to reward big nights cleanly into 9.0+).
  if (s.goals > 0) {
    const firstGoal = isGk ? 1.8 : isDef ? 1.35 : isMid ? 1.15 : 1.0
    const extraGoal = isGk ? 1.4 : isDef ? 1.1 : isMid ? 0.95 : 0.85
    delta += firstGoal + (s.goals - 1) * extraGoal
  }

  // Assists
  if (s.assists > 0) {
    delta += s.assists * (isDef ? 0.8 : 0.65)
  }

  // Goalkeeping contribution
  if (isGk) {
    if (s.saves > 0) {
      delta += Math.min(2.2, s.saves * 0.25)
    }
    if (s.goalsConceded > 0) {
      delta -= Math.min(2.0, s.goalsConceded * 0.35)
    }
    if (player.minutesPlayed >= 60 && s.goalsConceded === 0) {
      delta += 0.55
    }
  } else if (isDef) {
    if (s.goalsConceded > 0) {
      delta -= Math.min(1.2, s.goalsConceded * 0.22)
    }
    if (player.minutesPlayed >= 60 && s.goalsConceded === 0) {
      delta += 0.45
    }
  } else if (isMid) {
    if (s.goalsConceded > 0) {
      delta -= Math.min(0.6, s.goalsConceded * 0.08)
    }
    if (player.minutesPlayed >= 60 && s.goalsConceded === 0) {
      delta += 0.15
    }
  }

  // Attacking shot efficiency (non-goal shots on target rewarded; wasteful shooting slightly penalized).
  const nonGoalOnTarget = Math.max(0, s.shotsOnTarget - s.goals)
  const offTargetShots = Math.max(0, s.shots - s.shotsOnTarget)
  delta += Math.min(0.9, nonGoalOnTarget * 0.22)
  if (s.goals === 0 && offTargetShots >= 3) {
    delta -= Math.min(0.4, (offTargetShots - 2) * 0.12)
  }

  // Duels & discipline
  delta += Math.min(0.4, s.foulsSuffered * 0.08)
  delta -= Math.min(0.5, s.foulsCommitted * 0.08)
  delta -= Math.min(0.3, s.offsides * 0.1)
  delta -= s.yellowCards * 0.25
  delta -= s.redCards * 1.3
  delta -= s.ownGoals * 1.2

  // Team result influence for meaningful appearances (30+ minutes).
  if (player.minutesPlayed >= 30) {
    if (context.teamGoals > context.opponentGoals) {
      delta += 0.2
    } else if (context.teamGoals < context.opponentGoals) {
      delta -= 0.15
    }
  }

  // Cameo dampening: short late sub appearances stay closer to 6.5 unless decisive events happened.
  const hasDecisiveEvent = s.goals > 0 || s.assists > 0 || s.redCards > 0 || s.ownGoals > 0
  if (player.minutesPlayed < 15 && !hasDecisiveEvent) {
    delta *= 0.4
  }

  const raw = clamp(6.5 + delta, 3.0, 10.0)
  return Math.round(raw * 10) / 10
}
