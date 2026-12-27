import type { StandingsGroup } from '../api/types'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { standingsZoneColor } from '../standingsZones'
import { TeamLogo } from './common'

interface Props {
  group: StandingsGroup
  leagueCode: string
  /** Said above the table where there are several. */
  title?: string
  /** Only this many from the top. */
  limit?: number
  /** Whose rows are marked. */
  teamIds?: readonly string[]
  onNavigate: (route: Route) => void
}

/** A table in little room: place, team, matches, goal difference and points. */
export function MiniTable({ group, leagueCode, title, limit, teamIds = [], onNavigate }: Props) {
  const { t } = useI18n()

  return (
    <table className="mini-table">
      {title && <caption>{title}</caption>}
      <thead>
        <tr>
          <th scope="col" className="mini-table__rank">#</th>
          <th scope="col" className="mini-table__team">{t.table.team}</th>
          <th scope="col" title={t.table.playedTitle}>{t.table.played}</th>
          <th scope="col" title={t.table.differenceTitle}>{t.table.difference}</th>
          <th scope="col" className="mini-table__pts" title={t.table.pointsTitle}>{t.table.points}</th>
        </tr>
      </thead>
      <tbody>
        {group.rows.slice(0, limit).map(row => {
          const color = standingsZoneColor(row.note, row.noteColor)
          return (
            <tr key={row.team.id} className={teamIds.includes(row.team.id) ? 'mini-table__row--own' : undefined}>
              <td className="mini-table__rank" style={color ? { boxShadow: `inset 3px 0 0 ${color}` } : undefined} title={row.note ?? undefined}>{row.rank}</td>
              <td className="mini-table__team">
                <button className="mini-table__link" onClick={() => onNavigate({ view: 'team', leagueCode, teamId: row.team.id })}>
                  <TeamLogo team={row.team} size={18} />
                  <span>{row.team.shortName}</span>
                </button>
              </td>
              <td>{row.played}</td>
              <td>{row.goalDifference > 0 ? `+${row.goalDifference}` : row.goalDifference}</td>
              <td className="mini-table__pts">{row.points}</td>
            </tr>
          )
        })}
      </tbody>
    </table>
  )
}
