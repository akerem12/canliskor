import { useEffect, useId, useState } from 'react'
import { useFetch } from '../api/useFetch'
import { EmptyState, Skeleton } from '../components/common'
import { BarChartIcon, CalendarIcon, ChevronRightIcon, FlagIcon } from '../components/Icons'
import { TabBar } from '../components/TabBar'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { tabFromUrl, writeTabToUrl } from '../urlTab'
import { getF1Calendar, getF1ConstructorStandings, getF1DriverStandings, getF1Pictures, getF1Seasons } from './api'
import { driverName, FirstConstructorsSeason, formatPoints, formatStart, nextRace } from './f1'
import { OutdatedNotice, SourceNote } from './F1Notes'
import { DriverPhoto, TeamLogo } from './F1Pictures'
import type { F1Race } from './types'

const tabs = ['schedule', 'drivers', 'constructors'] as const
type Tab = typeof tabs[number]

interface Props {
  /** Undefined for the latest one. */
  season: number | undefined
  onNavigate: (route: Route) => void
}

/** A Formula 1 season, any since 1950: its races with their winners, and both championships. */
export function F1Page({ season: chosen, onNavigate }: Props) {
  const { t } = useI18n()
  const tabIdPrefix = useId()
  const seasons = useFetch('f1/seasons', getF1Seasons)
  const season = chosen ?? seasons.data?.seasons[0]
  const [tab, setTab] = useState<Tab>(() => tabFromUrl(tabs) ?? 'schedule')
  const pickTab = (picked: Tab) => {
    setTab(picked)
    writeTabToUrl(picked)
  }

  useEffect(() => {
    document.title = `${t.f1.title}${season ? ` ${season}` : ''} · CanlıSkor`
  }, [t.f1.title, season])

  // A linked season can be shown even if the list of seasons can't.
  const known = seasons.data?.seasons ?? []
  const options = season === undefined || known.includes(season) ? known : [season, ...known]

  return (
    <main id="main-content" className="page" aria-label={t.f1.title}>
      <header className="f1-head">
        <h2 className="page__title"><FlagIcon size={24} /><span>{t.f1.title}</span></h2>
        {season !== undefined && (
          <label className="f1-season">
            <span>{t.f1.season}</span>
            <select value={season} onChange={e => onNavigate({ view: 'f1', season: Number(e.target.value), tab })}>
              {options.map(year => <option key={year} value={year}>{year}</option>)}
            </select>
          </label>
        )}
      </header>

      {season === undefined && seasons.loading && <section className="panel"><Skeleton rows={12} /></section>}
      {season === undefined && seasons.error && (
        <section className="panel">
          <EmptyState icon={<FlagIcon size={28} />} title={t.f1.unavailable} hint={seasons.error} onRetry={seasons.retry} />
        </section>
      )}
      {season !== undefined && (
        <>
          <TabBar
            className="tabs team__tabs"
            ariaLabel={t.f1.sections}
            options={tabs.map(id => ({ id, label: t.f1.tabs[id] }))}
            active={tab}
            onChange={pickTab}
            idPrefix={tabIdPrefix}
          />
          <div role="tabpanel" id={`${tabIdPrefix}-panel-${tab}`} aria-labelledby={`${tabIdPrefix}-tab-${tab}`}>
            {tab === 'schedule' && <Schedule season={season} onNavigate={onNavigate} />}
            {tab === 'drivers' && <DriverStandings season={season} onNavigate={onNavigate} />}
            {tab === 'constructors' && <ConstructorStandings season={season} onNavigate={onNavigate} />}
          </div>
        </>
      )}
      <SourceNote />
    </main>
  )
}

function Schedule({ season, onNavigate }: { season: number; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const calendar = useFetch(`f1/${season}/races`, signal => getF1Calendar(season, signal))
  const open = (race: F1Race) => onNavigate({ view: 'f1-race', season, round: race.round })
  const next = nextRace(calendar.data?.races ?? [])

  if (!calendar.data) {
    return (
      <section className="panel">
        {calendar.loading
          ? <Skeleton rows={12} height={34} />
          : <EmptyState icon={<CalendarIcon size={28} />} title={t.f1.scheduleUnavailable} hint={calendar.error ?? undefined} onRetry={calendar.retry} />}
      </section>
    )
  }
  if (calendar.data.races.length === 0) {
    return <section className="panel"><EmptyState icon={<CalendarIcon size={28} />} title={t.f1.noSchedule(season)} /></section>
  }

  return (
    <>
      <OutdatedNotice data={calendar.data} />
      {next && (
        <button className="f1-next" onClick={() => open(next)}>
          <span className="f1-next__label">{next.status === 'InProgress' ? t.f1.underWay : t.f1.nextRace}</span>
          <strong className="f1-next__name">{next.raceName}</strong>
          <span className="f1-next__when">{formatStart(next, t)}</span>
          <span className="f1-next__where">{next.circuit}</span>
        </button>
      )}
      <section className="league">
        <ol className="f1-races">
          {calendar.data.races.map(race => (
            <li key={race.round}>
              <button className="f1-race" onClick={() => open(race)}>
                <span className="f1-race__round" title={t.f1.round(race.round)}>{race.round}</span>
                <span className="f1-race__text">
                  <span className="f1-race__name">{race.raceName}</span>
                  <span className="f1-race__sub">{formatStart(race, t)}{race.country && ` · ${race.country}`}</span>
                </span>
                <span className="f1-race__result">
                  {race.winners.length > 0 ? (
                    <>
                      <span className="f1-race__label">{t.f1.winner}</span>
                      <span className="f1-race__winner">{race.winners.map(w => w.driver.familyName).join(' / ')}</span>
                    </>
                  ) : race.status === 'InProgress' && <span className="f1-race__winner">{t.f1.underWay}</span>}
                </span>
                <ChevronRightIcon size={15} className="league-list__chevron" />
              </button>
            </li>
          ))}
        </ol>
      </section>
    </>
  )
}

interface StandingsProps {
  season: number
  onNavigate: (route: Route) => void
}

function DriverStandings({ season, onNavigate }: StandingsProps) {
  const { t } = useI18n()
  const standings = useFetch(`f1/${season}/drivers`, signal => getF1DriverStandings(season, signal))
  const photos = useFetch(`f1/${season}/pictures/drivers`, signal => getF1Pictures(season, 'drivers', signal)).data?.pictures ?? {}

  return (
    <StandingsPanel standings={standings} firstColumn={t.f1.driver} emptyHint={undefined}>
      {standings.data?.rows.map(row => (
        <tr key={row.driver.id} className="table__row">
          <td className="table__rank">{row.position ?? '–'}</td>
          <td className="table__team">
            <button className="f1-link" onClick={() => onNavigate({ view: 'f1-driver', id: row.driver.id })}>
              <DriverPhoto driver={row.driver} images={photos[row.driver.id]} size={36} />
              <span className="f1-who">
                <span className="f1-who__name">{driverName(row.driver)}</span>
                <span className="f1-who__team">{row.teams.join(', ')}</span>
              </span>
            </button>
          </td>
          <td>{row.wins}</td>
          <td className="table__points">{formatPoints(row.points, t)}</td>
        </tr>
      ))}
    </StandingsPanel>
  )
}

function ConstructorStandings({ season, onNavigate }: StandingsProps) {
  const { t } = useI18n()
  const standings = useFetch(`f1/${season}/constructors`, signal => getF1ConstructorStandings(season, signal))
  const logos = useFetch(`f1/${season}/pictures/constructors`, signal => getF1Pictures(season, 'constructors', signal)).data?.pictures ?? {}

  return (
    <StandingsPanel
      standings={standings}
      firstColumn={t.f1.team}
      emptyHint={season < FirstConstructorsSeason ? t.f1.constructorsSince(FirstConstructorsSeason) : undefined}
    >
      {standings.data?.rows.map(row => (
        <tr key={row.id} className="table__row">
          <td className="table__rank">{row.position ?? '–'}</td>
          <td className="table__team">
            <button className="f1-link" onClick={() => onNavigate({ view: 'f1-team', id: row.id })}>
              <TeamLogo id={row.id} name={row.team} images={logos[row.id]} size={34} />
              <span className="f1-who"><span className="f1-who__name">{row.team}</span></span>
            </button>
          </td>
          <td>{row.wins}</td>
          <td className="table__points">{formatPoints(row.points, t)}</td>
        </tr>
      ))}
    </StandingsPanel>
  )
}

/** What both championships have in common: loading, failing, being empty, and the table's head. */
function StandingsPanel({ standings, firstColumn, emptyHint, children }: {
  standings: {
    data: { rows: unknown[]; lastUpdatedUtc: string; outdated: boolean } | null
    loading: boolean
    error: string | null
    retry: () => void
  }
  firstColumn: string
  emptyHint: string | undefined
  children: React.ReactNode
}) {
  const { t } = useI18n()
  const { data, loading, error, retry } = standings

  return (
    <>
      {data && <OutdatedNotice data={data} />}
      <section className="panel">
        {loading && <Skeleton rows={12} />}
        {error && <EmptyState icon={<BarChartIcon size={28} />} title={t.f1.standingsUnavailable} hint={error} onRetry={retry} />}
        {data && (data.rows.length === 0
          ? <EmptyState icon={<BarChartIcon size={28} />} title={t.f1.noStandings} hint={emptyHint ?? t.f1.noStandingsHint} />
          : (
            <div className="table-wrap">
              <table className="table f1-table">
                <thead>
                  <tr>
                    <th className="table__rank" scope="col">#</th>
                    <th className="table__team" scope="col">{firstColumn}</th>
                    <th scope="col">{t.f1.wins}</th>
                    <th scope="col">{t.f1.points}</th>
                  </tr>
                </thead>
                <tbody>{children}</tbody>
              </table>
            </div>
          ))}
      </section>
    </>
  )
}
