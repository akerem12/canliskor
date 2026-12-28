// The picture somebody sends to friends: one match, drawn on a canvas in the browser. Words and shapes of the site's own
// only; crests and photos belong to others, and a canvas with their pictures couldn't be saved anyway.

import type { Match, MatchEvent } from './api/types'
import { isInPlay } from './api/types'
import type { Dictionary } from './i18n/en'
import { scorersBySide, shortPlayerName } from './matchEvents'
import { formatDateWithWeekday, formatKickoff } from './time'

export interface ShareCard {
  league: string
  date: string
  home: string
  away: string
  /** Between the two: "2 - 1", or when it starts. */
  middle: string
  /** Below it: "Full time", "67'"; empty if there is nothing to add. */
  status: string
  /** "Icardi 23', 67'", a line each. */
  homeScorers: string[]
  awayScorers: string[]
  /** Where more is to be found, e.g. "canliskor.onrender.com". */
  site: string
}

/** More goalscorers than this don't fit. */
const MaxScorers = 4

export function shareCardOf(match: Match, leagueName: string, events: MatchEvent[], isHidden: boolean, site: string, t: Dictionary): ShareCard {
  const score = isHidden ? null : match.score
  const scorers = score ? scorersBySide(events) : { home: [], away: [] }
  const lines = (side: typeof scorers.home) => {
    const all = side.map(({ name, goals }) => `${name ? shortPlayerName(name) : t.match.unknownPlayer} ${goals.map(goal =>
      goal.clock + (goal.type === 'PenaltyGoal' ? ` ${t.match.penaltyShort}` : goal.type === 'OwnGoal' ? ` ${t.match.ownGoal}` : '')).join(', ')}`)
    return all.length > MaxScorers ? [...all.slice(0, MaxScorers - 1), `+${all.length - MaxScorers + 1}`] : all
  }

  return {
    league: leagueName,
    date: formatDateWithWeekday(match.kickoff, t),
    home: match.homeTeam.name,
    away: match.awayTeam.name,
    middle: score ? `${score.home} - ${score.away}` : formatKickoff(match, t),
    status: match.status === 'Postponed' ? t.status.postponed
      : match.status === 'Cancelled' ? t.status.cancelled
      : !score ? ''
      : match.status === 'HalfTime' ? t.status.halfTime
      : isInPlay(match.status) ? match.clock ?? t.status.live
      : t.status.fullTime,
    homeScorers: lines(scorers.home),
    awayScorers: lines(scorers.away),
    site,
  }
}

export const ShareCardSize = 1080

/** Words over as many lines as they need, two at most; what is still too wide is drawn smaller. */
export function wrapName(name: string, width: number, widthOf: (text: string) => number): string[] {
  if (widthOf(name) <= width) return [name]
  const words = name.split(' ')
  let best: string[] = [name]
  let bestWidth = Infinity
  for (let i = 1; i < words.length; i++) {
    const lines = [words.slice(0, i).join(' '), words.slice(i).join(' ')]
    const widest = Math.max(...lines.map(widthOf))
    if (widest < bestWidth) [best, bestWidth] = [lines, widest]
  }
  return best
}

export function drawShareCard(canvas: HTMLCanvasElement, card: ShareCard) {
  const c = canvas.getContext('2d')
  if (!c) return
  const size = ShareCardSize
  canvas.width = size
  canvas.height = size

  // The stadium of the match page: dark red, lights from both sides, the stands as arcs.
  const ground = c.createLinearGradient(0, 0, 0, size)
  ground.addColorStop(0, '#3a1a21')
  ground.addColorStop(0.6, '#261318')
  ground.addColorStop(1, '#140c0e')
  c.fillStyle = ground
  c.fillRect(0, 0, size, size)
  for (const x of [0, size]) {
    const light = c.createRadialGradient(x, 250, 0, x, 250, 560)
    light.addColorStop(0, 'rgba(255, 96, 108, 0.34)')
    light.addColorStop(1, 'rgba(255, 96, 108, 0)')
    c.fillStyle = light
    c.fillRect(0, 0, size, size)
  }
  c.lineWidth = 3
  for (let row = 0; row < 6; row++) {
    c.strokeStyle = `rgba(255, 179, 185, ${0.2 - row * 0.03})`
    c.beginPath()
    c.moveTo(-60, 150 + row * 34)
    c.quadraticCurveTo(size / 2, 360 + row * 40, size + 60, 150 + row * 34)
    c.stroke()
  }

  c.textAlign = 'center'
  c.textBaseline = 'middle'
  const font = (px: number, weight: number) => `${weight} ${px}px Inter, system-ui, sans-serif`
  const write = (text: string, x: number, y: number, px: number, weight: number, color: string, width: number) => {
    c.font = font(px, weight)
    const wide = c.measureText(text).width
    if (wide > width) c.font = font(Math.floor(px * width / wide), weight)
    c.fillStyle = color
    c.fillText(text, x, y)
  }

  write(card.league, size / 2, 96, 44, 700, '#ffffff', 960)
  write(card.date, size / 2, 158, 32, 500, '#dccdd0', 960)

  for (const [name, x] of [[card.home, 270], [card.away, 810]] as const) {
    c.font = font(58, 750)
    const lines = wrapName(name, 460, text => c.measureText(text).width)
    lines.forEach((line, i) => write(line, x, 400 + (i - (lines.length - 1) / 2) * 68, 58, 750, '#ffffff', 460))
  }

  write(card.middle, size / 2, 590, 190, 800, '#ffffff', 900)
  if (card.status) {
    c.font = font(34, 700)
    const wide = c.measureText(card.status).width + 56
    c.fillStyle = '#c72a39'
    c.beginPath()
    c.roundRect(size / 2 - wide / 2, 704, wide, 60, 30)
    c.fill()
    write(card.status, size / 2, 735, 34, 700, '#ffffff', 900)
  }
  for (const [lines, x] of [[card.homeScorers, 270], [card.awayScorers, 810]] as const) {
    lines.forEach((line, i) => write(line, x, 812 + i * 42, 30, 500, '#dccdd0', 480))
  }

  c.fillStyle = 'rgba(255, 255, 255, 0.14)'
  c.fillRect(60, 988, 960, 2)
  c.textAlign = 'left'
  c.font = font(36, 800)
  c.fillStyle = '#ffffff'
  c.fillText('Canlı', 60, 1034)
  c.fillStyle = '#ff8a92'
  c.fillText('Skor', 60 + c.measureText('Canlı').width, 1034)
  c.textAlign = 'right'
  c.font = font(28, 500)
  c.fillStyle = '#dccdd0'
  c.fillText(card.site, 1020, 1034)
}
