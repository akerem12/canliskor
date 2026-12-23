import { useEffect } from 'react'
import { useFetch } from '../api/useFetch'
import { EmptyState, Skeleton } from '../components/common'
import { FlagIcon } from '../components/Icons'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { getF1Race, getF1Sprint } from './api'
import { driverName, formatPoints, formatStart, resultText } from './f1'
import { OutdatedNotice, SourceNote } from './F1Notes'
import type { F1RaceResult, F1Result } from './types'

interface Props {
  season: number
  round: number
  onNavigate: (route: Route) => void
  onBack: () => void
}

/** One race: when its sessions are, its result, and the sprint's if there is one. */
export function F1RacePage({ season, round, onNavigate, onBack }: Props) {
  const { t } = useI18n()
  const result = useFetch(`f1/${season}/${round}`, signal => getF1Race(season, round, signal))
  const race = result.data?.race
  const name = race?.raceName ?? t.f1.round(round)
  const place = race && [race.circuit, race.locality, race.country].filter(Boolean).join(', ')

  useEffect(() => {
    document.title = `${name} ${season} · CanlıSkor`
  }, [name, season])

  return (
    <main id="main-content" className="page" aria-label={`${name} ${season}`}>
      <header className="page__top">
        <button className="page__back" onClick={onBack}>{t.common.back}</button>
        <button className="page__crumb" onClick={() => onNavigate({ view: 'f1', season })}>{t.f1.title} {season}</button>
      </header>
      <h2 className="page__title"><FlagIcon size={24} /><span>{name}</span></h2>
      {race && <p className="page__intro">{t.f1.round(race.round)} · {place}</p>}

      {result.loading && <section className="panel"><Skeleton rows={12} /></section>}
      {result.error && (
        <section className="panel">
          <EmptyState icon={<FlagIcon size={28} />} title={t.f1.raceUnavailable} hint={result.error} onRetry={result.retry} />
        </section>
      )}
      {result.data && race && (
        <>
          <OutdatedNotice data={result.data} />
          <section className="panel">
            <h3 className="panel__title">{t.f1.weekend}</h3>
            <ul className="f1-sessions">
              {race.sessions.map(session => (
                <li key={session.type}><span>{t.f1.sessions[session.type]}</span><span>{formatStart(session, t)}</span></li>
              ))}
              <li className="f1-sessions__race"><span>{t.f1.race}</span><span>{formatStart(race, t)}</span></li>
            </ul>
          </section>
          <ResultPanel title={t.f1.raceResult} data={result.data} onNavigate={onNavigate} />
          {race.sessions.some(session => session.type === 'Sprint') && <SprintPanel season={season} round={round} onNavigate={onNavigate} />}
        </>
      )}
      <SourceNote />
    </main>
  )
}

function SprintPanel({ season, round, onNavigate }: Omit<Props, 'onBack'>) {
  const { t } = useI18n()
  const sprint = useFetch(`f1/${season}/${round}/sprint`, signal => getF1Sprint(season, round, signal))

  if (sprint.data) {
    return (
      <>
        <OutdatedNotice data={sprint.data} />
        <ResultPanel title={t.f1.sprintResult} data={sprint.data} onNavigate={onNavigate} />
      </>
    )
  }
  return (
    <section className="panel">
      <h3 className="panel__title">{t.f1.sprintResult}</h3>
      {sprint.loading
        ? <Skeleton rows={8} />
        : <EmptyState icon={<FlagIcon size={28} />} title={t.f1.resultUnavailable} hint={sprint.error ?? undefined} onRetry={sprint.retry} />}
    </section>
  )
}

function ResultPanel({ title, data, onNavigate }: { title: string; data: F1RaceResult; onNavigate: Props['onNavigate'] }) {
  const { t } = useI18n()

  return (
    <section className="panel">
      <h3 className="panel__title">{title}</h3>
      {data.results.length === 0
        ? <EmptyState icon={<FlagIcon size={28} />} title={t.f1.noResult[data.race.status]} hint={t.f1.noResultHint} />
        : <ResultTable results={data.results} onNavigate={onNavigate} />}
    </section>
  )
}

function ResultTable({ results, onNavigate }: { results: F1Result[]; onNavigate: Props['onNavigate'] }) {
  const { t } = useI18n()

  return (
    <div className="table-wrap">
      <table className="table f1-table">
        <thead>
          <tr>
            <th className="table__rank" scope="col">#</th>
            <th className="table__team" scope="col">{t.f1.driver}</th>
            <th className="table__wide" scope="col">{t.f1.grid}</th>
            <th className="table__wide" scope="col">{t.f1.laps}</th>
            <th className="f1-time" scope="col">{t.f1.time}</th>
            <th scope="col">{t.f1.points}</th>
          </tr>
        </thead>
        <tbody>
          {/* By place in the list: a driver of the 1950s who took over another car is in it twice. */}
          {results.map((row, index) => (
            <tr key={index} className="table__row">
              <td className="table__rank">{row.outcome === 'Classified' ? row.position : '–'}</td>
              <td className="table__team">
                <span className="f1-who">
                  <span className="f1-who__name">
                    <button className="f1-link" onClick={() => onNavigate({ view: 'f1-driver', id: row.driver.id })}>{driverName(row.driver)}</button>
                    {row.fastestLap && <abbr className="f1-fastest" title={t.f1.fastestLap}>{t.f1.fastestLapShort}</abbr>}
                  </span>
                  <span className="f1-who__team">{row.team}</span>
                </span>
              </td>
              <td className="table__wide">{row.grid ?? '–'}</td>
              <td className="table__wide">{row.laps ?? '–'}</td>
              <td className={row.outcome === 'Classified' ? 'f1-time' : 'f1-time f1-time--out'}>{resultText(row, t)}</td>
              <td className="table__points">{formatPoints(row.points, t)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
