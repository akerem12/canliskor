import { Fragment } from 'react'
import type { ReactNode } from 'react'
import type { MatchStat } from '../api/types'
import type { Dictionary } from '../i18n/en'
import { useI18n } from '../i18n/useI18n'
import { homeShare } from '../matchStats'

const isPercentage = (stat: MatchStat) => stat.type === 'Possession' || stat.type === 'PassAccuracy'

const figure = (stat: MatchStat, value: number, t: Dictionary) =>
  isPercentage(stat) ? t.match.percent(value.toLocaleString(t.locale, { maximumFractionDigits: 1 })) : value.toLocaleString(t.locale)

/** Both sides' figures and a bar that shares itself out between them; with nothing on either side it stays empty. */
export function StatBars({ stats }: { stats: MatchStat[] }) {
  const { t } = useI18n()

  return (
    <dl className="bars">
      {stats.map(stat => {
        const share = homeShare(stat)
        return (
          <div key={stat.type} className="bars__item">
            <dt>{t.match.stats[stat.type]}</dt>
            <dd>{figure(stat, stat.home, t)}</dd>
            <dd>{figure(stat, stat.away, t)}</dd>
            <dd className="bars__line" aria-hidden>
              {share !== null && share > 0 && <span className="bars__home" style={{ width: `${share}%` }} />}
              {share !== null && share < 100 && <span className="bars__away" />}
            </dd>
          </div>
        )
      })}
    </dl>
  )
}

const attackingStatTypes = new Set<MatchStat['type']>(['Shots', 'ShotsOnTarget', 'BlockedShots', 'Corners', 'Offsides'])
const passingStatTypes = new Set<MatchStat['type']>(['TotalPasses', 'AccuratePasses', 'PassAccuracy', 'Crosses', 'LongBalls'])
const defenseStatTypes = new Set<MatchStat['type']>(['Tackles', 'Interceptions', 'Clearances', 'Saves', 'Fouls', 'YellowCards', 'RedCards'])

/**
 * Every figure there is, by what it is about.
 * @param children What belongs to the shots and corners, right below them.
 */
export function Stats({ stats, children }: { stats: MatchStat[]; children?: ReactNode }) {
  const { t } = useI18n()
  const grouped = new Set([...attackingStatTypes, ...passingStatTypes, ...defenseStatTypes])
  const groups = [
    { title: t.match.stats.Possession, items: stats.filter(stat => stat.type === 'Possession') },
    { title: t.match.statsGroups.attacking, items: stats.filter(stat => attackingStatTypes.has(stat.type)) },
    { title: t.match.statsGroups.passing, items: stats.filter(stat => passingStatTypes.has(stat.type)) },
    { title: t.match.statsGroups.defenseDiscipline, items: stats.filter(stat => defenseStatTypes.has(stat.type)) },
    { title: null, items: stats.filter(stat => stat.type !== 'Possession' && !grouped.has(stat.type)) },
  ]

  return (
    <section className="overview" aria-label={t.match.statistics}>
      {groups.map(({ title, items }) => (
        <Fragment key={title}>
          {items.length > 0 && (
            <div className="overview__card overview__card--bars">
              {title && <h3 className="overview__title">{title}</h3>}
              <StatBars stats={items} />
            </div>
          )}
          {title === t.match.statsGroups.attacking && children}
        </Fragment>
      ))}
    </section>
  )
}
