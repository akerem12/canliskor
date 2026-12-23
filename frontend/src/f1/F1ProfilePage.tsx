import { useEffect } from 'react'
import type { ReactNode } from 'react'
import { useFetch } from '../api/useFetch'
import { EmptyState, Skeleton } from '../components/common'
import { BarChartIcon, FlagIcon } from '../components/Icons'
import { useI18n } from '../i18n/useI18n'
import { formatDate } from '../time'
import { getF1Driver, getF1Team } from './api'
import { countryName, driverName, formatPoints } from './f1'
import { OutdatedNotice, SourceNote } from './F1Notes'
import { DriverPhoto, TeamLogo } from './F1Pictures'
import type { F1Career, F1Profile } from './types'

interface Props {
  id: string
  onBack: () => void
}

/** A driver: who they are, what they achieved, and every season. */
export function F1DriverPage({ id, onBack }: Props) {
  const { t } = useI18n()
  const profile = useFetch(`f1/driver/${id}`, signal => getF1Driver(id, signal))
  const { data } = profile
  const credit = usePictureCredit()
  const day = (date: string) => formatDate(`${date}T12:00:00+03:00`, t)

  return (
    <ProfilePage
      profile={profile}
      name={data && driverName(data.driver)}
      picture={data && <DriverPhoto driver={data.driver} images={data.pictures} size={112} onlyCredited={credit} />}
      facts={[
        data?.born && t.f1.born(day(data.born)),
        data?.died && t.f1.died(day(data.died)),
      ]}
      onBack={onBack}
    />
  )
}

/** A constructor, in the same way. */
export function F1TeamPage({ id, onBack }: Props) {
  const profile = useFetch(`f1/team/${id}`, signal => getF1Team(id, signal))
  const { data } = profile
  const credit = usePictureCredit()

  return (
    <ProfilePage
      profile={profile}
      name={data && data.team}
      picture={data && <TeamLogo id={data.id} name={data.team} images={data.pictures} size={80} onlyCredited={credit} />}
      facts={[]}
      onBack={onBack}
    />
  )
}

/** The free licences of photos ask for their author and licence to be named. */
function usePictureCredit() {
  const { t } = useI18n()
  return (pageUrl: string) => <a className="f1-profile__credit" href={pageUrl} target="_blank" rel="noreferrer">{t.f1.pictureCredit}</a>
}

function ProfilePage({ profile, name, picture, facts, onBack }: {
  profile: { data: F1Profile | null; loading: boolean; error: string | null; retry: () => void }
  name: string | null
  picture: ReactNode
  facts: (string | null | undefined)[]
  onBack: () => void
}) {
  const { t } = useI18n()
  const { data, loading, error, retry } = profile
  const shownFacts = [data?.countryCode && countryName(data.countryCode, t), ...facts].filter(Boolean)

  useEffect(() => {
    document.title = `${name ?? t.f1.title} · CanlıSkor`
  }, [name, t.f1.title])

  return (
    <main id="main-content" className="page" aria-label={name ?? t.f1.title}>
      <header className="page__top">
        <button className="page__back" onClick={onBack}>{t.common.back}</button>
      </header>

      {loading && <section className="panel"><Skeleton rows={12} /></section>}
      {error && (
        <section className="panel">
          <EmptyState icon={<FlagIcon size={28} />} title={t.f1.profileUnavailable} hint={error} onRetry={retry} />
        </section>
      )}
      {data && (
        <>
          <section className="panel f1-profile">
            {picture}
            <div className="f1-profile__text">
              <h2 className="f1-profile__name">{name}</h2>
              {shownFacts.length > 0 && <p className="f1-profile__facts">{shownFacts.join(' · ')}</p>}
              {data.career && data.career.titleYears.length > 0 && (
                <p className="f1-profile__titles">
                  <strong>{t.f1.championTimes(data.career.totals.titles)}</strong> {data.career.titleYears.join(', ')}
                </p>
              )}
            </div>
          </section>
          {data.career
            ? <><OutdatedNotice data={data} /><Career career={data.career} /></>
            : (
              <section className="panel">
                <EmptyState
                  icon={<BarChartIcon size={28} />}
                  title={data.careerMissing ? t.f1.careerUnavailable : t.f1.noCareer}
                  onRetry={data.careerMissing ? retry : undefined}
                />
              </section>
            )}
        </>
      )}
      <SourceNote careers />
    </main>
  )
}

function Career({ career: { totals, seasons } }: { career: F1Career }) {
  const { t } = useI18n()
  const position = (place: number | null) => (place === null ? '–' : t.f1.place(place))
  const percent = (share: number) => share.toLocaleString(t.locale, { style: 'percent', maximumFractionDigits: 1 })
  // Twelve for everybody, which fills the rows whether they have three, four or six.
  const stats: [label: string, value: string | number | null][] = [
    [t.f1.stats.titles, totals.titles],
    [t.f1.stats.wins, totals.wins],
    [t.f1.stats.podiums, totals.podiums],
    [t.f1.stats.poles, totals.poles],
    [t.f1.stats.fastestLaps, totals.fastestLaps],
    [t.f1.stats.starts, totals.starts],
    [t.f1.stats.winRate, totals.starts > 0 ? percent(totals.wins / totals.starts) : '–'],
    [t.f1.stats.points, formatPoints(totals.points, t)],
    [t.f1.stats.sprintWins, totals.sprintWins],
    [t.f1.stats.oneTwoFinishes, totals.oneTwoFinishes],
    [t.f1.stats.grandSlams, totals.grandSlams],
    [t.f1.stats.bestResult, position(totals.bestResult)],
    [t.f1.stats.bestChampionship, position(totals.bestChampionshipPosition)],
  ]
  const withTeams = seasons.some(season => season.teams.length > 0)

  return (
    <>
      <section className="panel">
        <h3 className="panel__title">{t.f1.careerTitle}</h3>
        <dl className="profile__stats f1-stats">
          {stats.filter(([, value]) => value !== null).map(([label, value]) => (
            <div key={label} className="profile__stat"><dd>{value}</dd><dt>{label}</dt></div>
          ))}
        </dl>
        {totals.grandSlams !== null && <p className="profile__note">{t.f1.grandSlamHint}</p>}
      </section>
      {seasons.length > 0 && (
        <section className="panel">
          <h3 className="panel__title">{t.f1.seasonsTitle}</h3>
          <div className="table-wrap">
            <table className="table f1-table f1-seasons">
              <thead>
                <tr>
                  <th className="table__team" scope="col">{t.f1.season}</th>
                  <th scope="col">{t.f1.standing}</th>
                  <th className="table__wide" scope="col">{t.f1.stats.starts}</th>
                  <th scope="col">{t.f1.wins}</th>
                  <th scope="col">{t.f1.stats.podiums}</th>
                  <th className="table__wide" scope="col">{t.f1.stats.poles}</th>
                  <th className="table__wide" scope="col" title={t.f1.stats.fastestLaps}>{t.f1.fastestLapShort}</th>
                  <th scope="col">{t.f1.points}</th>
                </tr>
              </thead>
              <tbody>
                {seasons.map((season, index) => (
                  <tr key={index} className="table__row">
                    <td className="table__team">
                      <span className="f1-who">
                        <span className="f1-who__name">{season.year}</span>
                        {withTeams && <span className="f1-who__team">{season.teams.join(', ')}</span>}
                      </span>
                    </td>
                    <td className={season.champion ? 'f1-champion' : undefined}>{season.position ?? '–'}</td>
                    <td className="table__wide">{season.starts}</td>
                    <td>{season.wins}</td>
                    <td>{season.podiums}</td>
                    <td className="table__wide">{season.poles}</td>
                    <td className="table__wide">{season.fastestLaps}</td>
                    <td className="table__points">{formatPoints(season.points, t)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      )}
    </>
  )
}
