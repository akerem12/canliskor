import { useEffect, useRef, useState } from 'react'
import { getLiveStandings } from '../api/http'
import type { Match, Standings } from '../api/types'
import { isInPlay } from '../api/types'
import { usePolled } from '../api/usePolled'
import { useI18n } from '../i18n/useI18n'
import { withLive } from '../liveStandings'
import type { Route } from '../route'
import { StandingsTable } from './StandingsTable'

const WhilePlayingMs = 30_000
const OtherwiseMs = 5 * 60_000

/**
 * A league's table; while matches are on, as it would be if they ended now, with the official one a press away.
 * @param changed Different whenever a score of the league is known to have changed.
 * @param onSettled The official table has taken in what was only live until now: it has to be loaded again.
 */
export function LiveStandings({ standings, teamIds, changed, onSettled, onNavigate }: {
  standings: Standings
  teamIds?: readonly string[]
  changed?: string
  onSettled: () => void
  onNavigate: (route: Route) => void
}) {
  const { t } = useI18n()
  const [wantsOfficial, setWantsOfficial] = useState(false)
  const { data: live } = usePolled(
    `live-standings/${standings.leagueCode}`,
    signal => getLiveStandings(standings.leagueCode, signal),
    table => ([...(table?.counted ?? []), ...(table?.notCounted ?? [])].some(match => isInPlay(match.status)) ? WhilePlayingMs : OtherwiseMs),
    changed,
  )

  const isLive = !!live && live.groups.length > 0

  const wasLive = useRef(false)
  const settled = useRef(onSettled)
  useEffect(() => {
    settled.current = onSettled
  }, [onSettled])
  useEffect(() => {
    if (wasLive.current && live === null) settled.current()
    wasLive.current = isLive
  }, [live, isLive])

  const shown = isLive && !wantsOfficial ? withLive(standings, live) : null

  return (
    <>
      {isLive && (
        <div className="filters table__views" role="group" aria-label={t.liveTable.view}>
          <button className="filters__item filters__item--live" aria-pressed={!wantsOfficial} onClick={() => setWantsOfficial(false)}>
            <span className="filters__dot" aria-hidden />{t.liveTable.live}
          </button>
          <button className="filters__item" aria-pressed={wantsOfficial} onClick={() => setWantsOfficial(true)}>{t.liveTable.official}</button>
        </div>
      )}
      <StandingsTable standings={shown?.standings ?? standings} moves={shown?.moves} teamIds={teamIds} onNavigate={onNavigate} />
      {shown && <p className="table__note">{t.liveTable.note} {t.liveTable.counted(live!.counted.map(describe).join(', '))}</p>}
      {live && live.notCounted.length > 0 && !wantsOfficial && <p className="table__note">{t.liveTable.notCounted(live.notCounted.map(describe).join(', '))}</p>}
    </>
  )
}

const describe = ({ homeTeam, awayTeam, score, status, clock }: Match) =>
  `${homeTeam.shortName} ${score ? `${score.home}-${score.away}` : '-'} ${awayTeam.shortName}${status === 'Live' && clock ? ` (${clock})` : ''}`
