import { useState } from 'react'
import { getLeagueForm } from '../api/http'
import type { Standings, TeamForm } from '../api/types'
import { useFetch } from '../api/useFetch'
import { useI18n } from '../i18n/useI18n'
import { formOf, pointsOf, tableOf } from '../leagueForm'
import type { FormPart } from '../leagueForm'
import type { Route } from '../route'
import { EmptyState, Skeleton } from './common'
import { BarChartIcon } from './Icons'
import { LiveStandings } from './LiveStandings'
import { StandingsTable } from './StandingsTable'

const views = ['all', 'home', 'away', 'lastFive'] as const
const useLeagueForm = (leagueCode: string) => useFetch(`league-form/${leagueCode}`, signal => getLeagueForm(leagueCode, signal))

interface Props {
  standings: Standings
  teamIds?: readonly string[]
  /** The official table has to be loaded again. */
  onSettled: () => void
  onNavigate: (route: Route) => void
}

/** A league's table, live while matches are on; and the same teams by their matches at home, away or lately, loaded when asked for. */
export function LeagueTables({ standings, teamIds, onSettled, onNavigate }: Props) {
  const { t } = useI18n()
  const [view, setView] = useState<typeof views[number]>('all')
  return (
    <>
      <div className="filters table__views" role="group" aria-label={t.teamForm.view}>
        {views.map(known => (
          <button key={known} className="filters__item" aria-pressed={known === view} onClick={() => setView(known)}>{t.teamForm.views[known]}</button>
        ))}
      </div>
      {view === 'all'
        ? <LiveStandings standings={standings} teamIds={teamIds} onSettled={onSettled} onNavigate={onNavigate} />
        : <FormTable part={view} standings={standings} teamIds={teamIds} onNavigate={onNavigate} />}
    </>
  )
}

function FormTable({ part, standings, teamIds, onNavigate }: Omit<Props, 'onSettled'> & { part: FormPart }) {
  const { t } = useI18n()
  const { data, loading, error, retry } = useLeagueForm(standings.leagueCode)
  if (loading) return <Skeleton rows={12} />
  if (error || !data) return <EmptyState icon={<BarChartIcon size={28} />} title={t.teamForm.unavailable} onRetry={retry} />
  if (data.groups.length === 0) return <EmptyState icon={<BarChartIcon size={28} />} title={t.teamForm.none} />
  return (
    <>
      <StandingsTable standings={tableOf(data, standings.leagueName, part)} teamIds={teamIds} onNavigate={onNavigate} />
      <p className="table__note">{t.teamForm.note}</p>
    </>
  )
}

/** How one team has been doing. Says nothing at all where the results don't tell. */
export function TeamFormCard({ leagueCode, teamId }: { leagueCode: string; teamId: string }) {
  const { data } = useLeagueForm(leagueCode)
  const form = data && formOf(data, teamId)
  return form && <TeamFormView form={form} />
}

const parts = ['all', 'home', 'away', 'lastTen', 'lastFive'] as const

export function TeamFormView({ form }: { form: TeamForm }) {
  const { t } = useI18n()
  const words = t.teamForm
  // The latest ten are the season where there have been no more, and so are the latest five.
  const shown = parts.filter(part => (part === 'lastTen' ? form.all.played > 10 : part === 'lastFive' ? form.all.played > 5 : true))
  return (
    <section className="panel" aria-label={words.title}>
      <h3 className="panel__title">{words.title}</h3>
      <div className="table-wrap">
        <table className="table table--form">
          <thead>
            <tr>
              <td />
              <th scope="col" title={t.table.playedTitle}>{t.table.played}</th>
              <th scope="col" title={t.table.wonTitle}>{t.table.won}</th>
              <th scope="col" title={t.table.drawnTitle}>{t.table.drawn}</th>
              <th scope="col" title={t.table.lostTitle}>{t.table.lost}</th>
              <th scope="col" title={t.table.goalsTitle}>{t.table.goals}</th>
              <th scope="col" title={words.pointsPerMatchTitle}>{words.pointsPerMatch}</th>
            </tr>
          </thead>
          <tbody>
            {shown.map(part => {
              const record = form[part]
              return (
                <tr key={part}>
                  <th scope="row">{words.rows[part]}</th>
                  <td>{record.played}</td>
                  <td>{record.wins}</td>
                  <td>{record.draws}</td>
                  <td>{record.losses}</td>
                  <td>{record.goalsFor}:{record.goalsAgainst}</td>
                  <td className="table__points">
                    {record.played === 0 ? '–' : (pointsOf(record) / record.played).toLocaleString(t.locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}
                  </td>
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>
      <p className="panel__note">{words.shutOut(form.cleanSheets, form.scoreless, form.all.played)}</p>
    </section>
  )
}
