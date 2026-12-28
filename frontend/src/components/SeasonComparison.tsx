import type { ReactNode } from 'react'
import { getTeamComparison } from '../api/http'
import type { Match, TeamRecord, TeamSeason } from '../api/types'
import { useFetch } from '../api/useFetch'
import { useI18n } from '../i18n/useI18n'
import { Skeleton } from './common'
import './charts.css'

const record = ({ wins, draws, losses }: TeamRecord) => `${wins}-${draws}-${losses}`
const letters = { Win: 'W', Draw: 'D', Loss: 'L' } as const

/**
 * Both teams' season up to the match, figure by figure.
 * @param fallback Shown instead if they can't be compared.
 */
export function SeasonComparison({ match, fallback = null }: { match: Match; fallback?: ReactNode }) {
  const { t } = useI18n()
  const { data, error, loading } = useFetch(`comparison/${match.leagueCode}/${match.id}`, signal => getTeamComparison(match.leagueCode, match.id, signal))
  if (loading) return <Skeleton rows={6} height={26} />
  if (error || !data?.home || !data.away) return fallback

  const words = t.analysis
  const perMatch = (goals: number, season: TeamSeason) =>
    (goals / season.all.played).toLocaleString(t.locale, { minimumFractionDigits: 1, maximumFractionDigits: 1 })
  const form = (season: TeamSeason) => (
    <ol className="form comparison__form">
      {season.last.map((result, i) => {
        const letter = letters[result]
        return <li key={i} className={`form__chip form__chip--small form__chip--${letter}`} title={t.team.resultName[letter]}>{t.team.resultLetter[letter]}</li>
      })}
    </ol>
  )
  const { home, away } = data
  const rows: [label: string, of: (season: TeamSeason) => ReactNode][] = [
    ...(home.rank !== null && away.rank !== null ? [[words.rank, season => season.rank] satisfies [string, (season: TeamSeason) => ReactNode]] : []),
    [words.record, season => record(season.all)],
    [words.scored, season => perMatch(season.all.goalsFor, season)],
    [words.conceded, season => perMatch(season.all.goalsAgainst, season)],
    [words.cleanSheets, season => words.outOf(season.cleanSheets, season.all.played)],
    [words.scoreless, season => words.outOf(season.scoreless, season.all.played)],
    [words.atVenue, season => record(season.atVenue)],
    [words.lastFive, form],
  ]

  return (
    <section className="overview__card" aria-label={words.comparison}>
      <header className="overview__head"><h3>{words.comparison}</h3></header>
      <table className="comparison">
        <thead>
          <tr><th scope="col">{match.homeTeam.shortName}</th><td /><th scope="col">{match.awayTeam.shortName}</th></tr>
        </thead>
        <tbody>
          {rows.map(([label, of]) => (
            <tr key={label}><td>{of(home)}</td><th scope="row">{label}</th><td>{of(away)}</td></tr>
          ))}
        </tbody>
      </table>
      <p className="overview__note">{words.comparisonNote}</p>
    </section>
  )
}
