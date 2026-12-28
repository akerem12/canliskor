import type { Match, MatchEvent, MatchStat } from './api/types'
import type { Dictionary } from './i18n/en'
import { isGoal } from './matchEvents'
import { parseClock } from './matchClock'

/** What a goal did to the match, for the team it counts for. */
export type GoalMeaning = { kind: 'lead' } | { kind: 'level' } | { kind: 'extend' | 'reduce'; by: number }

export function goalMeaning(scored: number, conceded: number): GoalMeaning {
  const difference = scored - conceded
  if (difference === 0) return { kind: 'level' }
  if (difference === 1) return { kind: 'lead' }
  return difference > 1 ? { kind: 'extend', by: difference } : { kind: 'reduce', by: -difference }
}

/** "45'+2'" as it is written in a sentence: "45+2". */
const minuteOf = (clock: string) => {
  const parsed = parseClock(clock)
  return parsed ? `${parsed.minute}${parsed.added ? `+${parsed.added}` : ''}` : null
}

/**
 * The match in a few sentences, put together from what is on record and from nothing else. Goals are only told if they
 * add up to the score, red cards if they are as many as the statistics say. Empty before kickoff, and for matches that
 * weren't played.
 */
export function matchSummary(match: Match, events: readonly MatchEvent[], stats: readonly MatchStat[], t: Dictionary): string[] {
  const words = t.summary
  const score = match.score
  if (!score || (match.status !== 'Live' && match.status !== 'HalfTime' && match.status !== 'Finished')) return []

  const name = (side: MatchEvent['side']) => (side === 'Home' ? match.homeTeam : match.awayTeam).name
  const result = `${match.homeTeam.name} ${score.home}-${score.away} ${match.awayTeam.name}`
  const sentences = [
    match.status === 'Finished' ? words.over(result)
    : match.status === 'HalfTime' ? words.halfTime(result)
    : words.soFar(result, minuteOf(match.clock ?? '')),
  ]

  const goals = events.filter(isGoal)
  const isComplete = goals.filter(goal => goal.side === 'Home').length === score.home && goals.filter(goal => goal.side === 'Away').length === score.away
  const figure = (type: MatchStat['type']) => stats.find(stat => stat.type === type)
  const reds = figure('RedCards')
  const hasAllReds = !reds || reds.home + reds.away === events.filter(event => event.type === 'RedCard').length

  let [home, away] = [0, 0]
  for (const event of events) {
    const { type, side, player } = event
    const minute = minuteOf(event.clock)
    if (isGoal(event)) {
      if (side === 'Home') home++
      else away++
      const meaning = side === 'Home' ? goalMeaning(home, away) : goalMeaning(away, home)
      const how = type === 'OwnGoal' ? 'own' : type === 'PenaltyGoal' ? 'penalty' : 'goal'
      if (isComplete && minute !== null) sentences.push(words.goal(name(side), minute, how, player, meaning))
    } else if (type === 'PenaltyMissed' && minute !== null) {
      sentences.push(words.penaltyMissed(name(side), minute, player))
    } else if (type === 'RedCard' && hasAllReds && minute !== null) {
      sentences.push(words.redCard(name(side), minute, player))
    }
  }

  const [shots, onTarget, possession] = [figure('Shots'), figure('ShotsOnTarget'), figure('Possession')]
  if (shots && onTarget && shots.home + shots.away > 0) sentences.push(words.shots(`${shots.home}-${shots.away}`, `${onTarget.home}-${onTarget.away}`))
  if (possession && possession.home + possession.away > 0) {
    const percent = (value: number) => t.match.percent(value.toLocaleString(t.locale))
    // Rounded one by one, 33.5 and 66.5 would be 101 together.
    const ofHome = Math.round((possession.home / (possession.home + possession.away)) * 100)
    sentences.push(words.possession(`${percent(ofHome)}-${percent(100 - ofHome)}`))
  }
  return sentences
}
