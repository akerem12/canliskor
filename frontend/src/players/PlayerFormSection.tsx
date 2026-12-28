import { useState } from 'react'
import type { ReactNode } from 'react'
import { ApiError, getCompetitions, getPlayerForm, getSquad, getStandings } from '../api/http'
import type { PlayerForm, PlayerNumbers, PlayerProfile, SquadPlayer, Team } from '../api/types'
import { useFetch } from '../api/useFetch'
import { EmptyState, HiddenScore, Skeleton, TeamLogo } from '../components/common'
import { BarChartIcon } from '../components/Icons'
import { TabBar } from '../components/TabBar'
import { useI18n } from '../i18n/useI18n'
import { useSpoilers } from '../spoilers'
import { isFriendly } from '../teamForm'
import { formatNumericDate } from '../time'
import { betterOf, figuresOf, figuresOfForm, formatValue, isEnough, measures, minMatches, minMinutes, spansOf, valueOf } from './playerForm'
import type { Measure } from './playerForm'

interface Props {
  profile: PlayerProfile
  /** The league the player was found in. */
  foundIn: string
  /** Which competition is looked at: null until one is picked. */
  league: string | null
  onLeague: (league: string) => void
}

/** Null if the source has nothing about the player there. That is an answer too, not a failure. */
const useForm = (leagueCode: string, playerId: string) =>
  useFetch<{ form: PlayerForm | null }>(`player-form/${leagueCode}/${playerId}`, async signal => {
    try {
      return { form: await getPlayerForm(leagueCode, playerId, signal) }
    } catch (error) {
      if (error instanceof ApiError && error.code === 'notFound') return { form: null }
      throw error
    }
  })

/** The followed competitions the player is in, friendlies left out, as chips; below them what there is for the one picked. */
function InCompetition({ profile, foundIn, league, onLeague, children }: Props & { children: (leagueCode: string) => ReactNode }) {
  const { t } = useI18n()
  const followed = useFetch('competitions', getCompetitions)
  if (followed.loading) return <Skeleton rows={6} />

  const known = new Map((followed.data ?? []).map(({ code, name }) => [code, name]))
  const codes = [...new Set([foundIn, ...profile.competitions.map(competition => competition.leagueCode)])]
    .filter((code): code is string => code !== null && !isFriendly(code) && (known.has(code) || code === foundIn))
  const current = league !== null && codes.includes(league) ? league : codes[0]
  if (current === undefined) return <p className="sheet__empty">{t.player.form.noCompetition}</p>

  return (
    <>
      {codes.length > 1 && (
        <TabBar
          className="quickbar profile__tabs"
          buttonClass="chip"
          activeButtonClass="chip chip--active"
          ariaLabel={t.player.competitions}
          options={codes.map(code => ({ id: code, label: known.get(code) ?? code }))}
          active={current}
          onChange={onLeague}
        />
      )}
      {children(current)}
    </>
  )
}

function MeasurePicker({ measure, onChange }: { measure: Measure; onChange: (measure: Measure) => void }) {
  const { t } = useI18n()
  return (
    <div className="filters numbers__measures" role="group" aria-label={t.player.form.measure}>
      {measures.map(known => (
        <button key={known} className="filters__item" aria-pressed={known === measure} onClick={() => onChange(known)}>{t.player.form.measures[known]}</button>
      ))}
    </div>
  )
}

const isKeeper = (profile: PlayerProfile, form: PlayerForm) => (profile.position ? profile.position === 'Goalkeeper' : form.season.saves > 0)

/** The season beside the latest matches, and those matches one by one. */
export function PlayerFormSection(props: Props) {
  return <InCompetition {...props}>{leagueCode => <Form key={leagueCode} leagueCode={leagueCode} profile={props.profile} />}</InCompetition>
}

function Form({ leagueCode, profile }: { leagueCode: string; profile: PlayerProfile }) {
  const { t } = useI18n()
  const { data, loading, error, retry } = useForm(leagueCode, profile.id)
  if (loading) return <Skeleton rows={8} />
  if (error || !data) return <EmptyState icon={<BarChartIcon size={24} />} title={t.player.form.unavailable} onRetry={retry} />
  if (!data.form || data.form.season.matches === 0) return <p className="sheet__empty">{t.player.form.notPlayed}</p>
  return <PlayerNumbersView form={data.form} isGoalkeeper={isKeeper(profile, data.form)} />
}

export function PlayerNumbersView({ form, isGoalkeeper }: { form: PlayerForm; isGoalkeeper: boolean }) {
  const { t } = useI18n()
  const { isHidden } = useSpoilers()
  const [measure, setMeasure] = useState<Measure>('per90')
  const words = t.player.form
  const spans = spansOf(form)
  const figures = figuresOfForm(isGoalkeeper, form)
  const isShort = spans.some(span => !isEnough(form[span], measure, span))
  const isPartly = spans.some(span => isEnough(form[span], measure, span) && figures.some(figure => valueOf(form[span], figure, measure, span) === null))
  const count = (value: number) => value.toLocaleString(t.locale)

  return (
    <div className="numbers">
      <MeasurePicker measure={measure} onChange={setMeasure} />
      <div className="table-wrap">
        <table className="numbers__table">
          <thead>
            <tr><td />{spans.map(span => <th key={span} scope="col">{words.spans[span]}</th>)}</tr>
          </thead>
          <tbody>
            <tr className="numbers__base"><th scope="row">{words.matches}</th>{spans.map(span => <td key={span}>{count(form[span].matches)}</td>)}</tr>
            <tr className="numbers__base"><th scope="row">{words.minutes}</th>{spans.map(span => <td key={span}>{count(form[span].minutes)}</td>)}</tr>
            {figures.map(figure => (
              <tr key={figure}>
                <th scope="row">{words.figures[figure]}</th>
                {spans.map(span => <td key={span}>{formatValue(valueOf(form[span], figure, measure, span), figure, measure, t.locale)}</td>)}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {isShort && <p className="profile__note">{measure === 'per90' ? words.needMinutes(minMinutes.season, minMinutes.lastTen, minMinutes.lastFive) : words.needMatches(minMatches)}</p>}

      {isPartly && <p className="profile__note">{words.partlyCounted}</p>}

      <h3 className="detail__heading numbers__heading">{words.latest}</h3>
      <div className="table-wrap">
        <table className="career-table numbers__matches">
          <thead>
            <tr>
              <th className="career-table__season" scope="col">{words.match}</th>
              <th scope="col">{words.result}</th>
              <th scope="col" title={words.minutes}>{words.minutesShort}</th>
              {(isGoalkeeper ? ['saves', 'goalsConceded'] as const : ['goals', 'assists'] as const).map(figure => (
                <th key={figure} scope="col" title={words.figures[figure]}>{words.short[figure]}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {form.matches.map(({ match, teamId, numbers }) => {
              const isHome = match.homeTeam.id === teamId
              const opponent = isHome ? match.awayTeam : match.homeTeam
              const [own, other] = isHome ? [match.score?.home, match.score?.away] : [match.score?.away, match.score?.home]
              return (
                <tr key={match.id}>
                  <td className="career-table__season">
                    <span className="numbers__opponent">
                      <TeamLogo team={opponent} size={16} />
                      <span>{opponent.shortName} <small>{isHome ? words.home : words.away} · {formatNumericDate(match.kickoff, t)}</small></span>
                    </span>
                  </td>
                  <td>{isHidden(match) ? <HiddenScore /> : `${own ?? '–'}-${other ?? '–'}`}</td>
                  <td>{numbers.minutes}</td>
                  {(isGoalkeeper ? [numbers.saves, numbers.goalsConceded] : [numbers.goals, numbers.assists]).map((value, i) => (
                    <td key={i} className={value > 0 && !isGoalkeeper ? 'career-table__hi' : undefined}>{value}</td>
                  ))}
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>
      <p className="profile__note">{words.note}</p>
    </div>
  )
}

/** This player beside another one of the same competition, season and kind: a goalkeeper only beside a goalkeeper. */
export function PlayerComparison(props: Props) {
  return <InCompetition {...props}>{leagueCode => <Compare key={leagueCode} leagueCode={leagueCode} profile={props.profile} />}</InCompetition>
}

function Compare({ leagueCode, profile }: { leagueCode: string; profile: PlayerProfile }) {
  const { t } = useI18n()
  const words = t.player.form
  const own = useForm(leagueCode, profile.id)
  const standings = useFetch(`standings/${leagueCode}`, signal => getStandings(leagueCode, signal))
  const [team, setTeam] = useState<Team | null>(null)
  const [other, setOther] = useState<SquadPlayer | null>(null)

  if (own.loading || standings.loading) return <Skeleton rows={6} />
  if (own.error || !own.data || standings.error || !standings.data) {
    return <EmptyState icon={<BarChartIcon size={24} />} title={words.unavailable} onRetry={own.error ? own.retry : standings.retry} />
  }
  const { form } = own.data
  if (!form || form.season.matches === 0) return <p className="sheet__empty">{words.notPlayed}</p>

  const teams = standings.data.groups.flatMap(group => group.rows.map(row => row.team))
    .filter((known, i, all) => all.findIndex(({ id }) => id === known.id) === i)
    .sort((a, b) => a.name.localeCompare(b.name, t.locale))
  const isGoalkeeper = isKeeper(profile, form)

  return (
    <div className="numbers">
      <div className="numbers__pick">
        <label>
          <span>{words.team}</span>
          <select
            value={team?.id ?? ''}
            onChange={e => {
              setTeam(teams.find(({ id }) => id === e.target.value) ?? null)
              setOther(null)
            }}
          >
            <option value="">{words.pickTeam}</option>
            {teams.map(({ id, name }) => <option key={id} value={id}>{name}</option>)}
          </select>
        </label>
        {team
          ? <OtherPlayer key={team.id} leagueCode={leagueCode} teamId={team.id} not={profile.id} isGoalkeeper={isGoalkeeper} picked={other} onPick={setOther} />
          : <label><span>{words.player}</span><select disabled><option>{words.pickPlayer}</option></select></label>}
      </div>
      {!other && <p className="profile__note">{isGoalkeeper ? words.compareHowGoalkeeper : words.compareHow}</p>}
      {other && <Versus key={other.id} leagueCode={leagueCode} first={{ name: profile.name, numbers: form.season }} other={other} isGoalkeeper={isGoalkeeper} />}
    </div>
  )
}

function OtherPlayer({ leagueCode, teamId, not, isGoalkeeper, picked, onPick }: {
  leagueCode: string
  teamId: string
  not: string
  isGoalkeeper: boolean
  picked: SquadPlayer | null
  onPick: (player: SquadPlayer | null) => void
}) {
  const { t } = useI18n()
  const words = t.player.form
  const squad = useFetch(`squad/${leagueCode}/${teamId}`, signal => getSquad(leagueCode, teamId, signal))
  // Whoever hasn't played yet has nothing to compare.
  const players = (squad.data?.players ?? [])
    .filter(({ id, position, season }) => id !== not && position !== null && (position === 'Goalkeeper') === isGoalkeeper && (season === null || season.appearances > 0))
    .sort((a, b) => a.name.localeCompare(b.name, t.locale))
  return (
    <label>
      <span>{words.player}</span>
      {squad.error
        ? <button className="textlink" onClick={squad.retry}>{t.common.tryAgain}</button>
        : (
          <select disabled={squad.loading} value={picked?.id ?? ''} onChange={e => onPick(players.find(({ id }) => id === e.target.value) ?? null)}>
            <option value="">{squad.loading ? words.loading : words.pickPlayer}</option>
            {players.map(({ id, name }) => <option key={id} value={id}>{name}</option>)}
          </select>
        )}
    </label>
  )
}

interface Compared {
  name: string
  numbers: PlayerNumbers
}

function Versus({ leagueCode, first, other, isGoalkeeper }: { leagueCode: string; first: Compared; other: SquadPlayer; isGoalkeeper: boolean }) {
  const { t } = useI18n()
  const { data, loading, error, retry } = useForm(leagueCode, other.id)
  if (loading) return <Skeleton rows={8} />
  if (error || !data) return <EmptyState icon={<BarChartIcon size={24} />} title={t.player.form.unavailable} onRetry={retry} />
  if (!data.form || data.form.season.matches === 0) return <p className="sheet__empty">{t.player.form.otherNotPlayed(other.name)}</p>
  return <ComparisonView first={first} second={{ name: other.name, numbers: data.form.season }} isGoalkeeper={isGoalkeeper} />
}

export function ComparisonView({ first, second, isGoalkeeper }: { first: Compared; second: Compared; isGoalkeeper: boolean }) {
  const { t } = useI18n()
  const words = t.player.form
  const [measure, setMeasure] = useState<Measure>('per90')
  const tooShort = [first, second].filter(({ numbers }) => !isEnough(numbers, measure, 'season'))
  const count = (value: number) => value.toLocaleString(t.locale)

  return (
    <>
      <MeasurePicker measure={measure} onChange={setMeasure} />
      <table className="numbers__table numbers__table--two">
        <thead>
          <tr><th scope="col">{first.name}</th><td /><th scope="col">{second.name}</th></tr>
        </thead>
        <tbody>
          <tr className="numbers__base"><td>{count(first.numbers.matches)}</td><th scope="row">{words.matches}</th><td>{count(second.numbers.matches)}</td></tr>
          <tr className="numbers__base"><td>{count(first.numbers.minutes)}</td><th scope="row">{words.minutes}</th><td>{count(second.numbers.minutes)}</td></tr>
          {tooShort.length === 0 && figuresOf(isGoalkeeper, first.numbers, second.numbers).map(figure => {
            const values = [first, second].map(({ numbers }) => valueOf(numbers, figure, measure, 'season'))
            // In all, whoever has played more has more: that says nothing about who is better.
            const better = measure === 'total' ? null : betterOf(figure, values[0], values[1])
            const cell = (i: 0 | 1) => (
              <td className={better === i ? 'numbers__better' : undefined}>
                {formatValue(values[i], figure, measure, t.locale)}
                {better === i && <span className="visually-hidden"> ({words.better})</span>}
              </td>
            )
            return <tr key={figure}>{cell(0)}<th scope="row">{words.figures[figure]}</th>{cell(1)}</tr>
          })}
        </tbody>
      </table>
      <p className="profile__note">
        {tooShort.length === 0 ? words.compareNote
          : measure === 'per90' ? words.tooFewMinutes(tooShort.map(({ name }) => name).join(', '), minMinutes.season)
          : words.tooFewMatches(tooShort.map(({ name }) => name).join(', '), minMatches)}
      </p>
    </>
  )
}
