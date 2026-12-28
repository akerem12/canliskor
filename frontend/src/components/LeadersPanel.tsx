import { useMemo, useState } from 'react'
import { getLeaderBoards, getLeagueLeaders, getSquad } from '../api/http'
import type { BoardGroup, LeaderBoard, LeagueLeader } from '../api/types'
import { useFetch } from '../api/useFetch'
import { assignRanks, rankClubLeaders } from '../clubLeaders'
import type { ClubLeader } from '../clubLeaders'
import { useI18n } from '../i18n/useI18n'
import { PlayerName } from '../players/PlayerName'
import type { Route } from '../route'
import { EmptyState, PlayerAvatar, Skeleton, TeamLogo } from './common'
import { BarChartIcon, TrophyIcon } from './Icons'
import { TabBar } from './TabBar'

const DefaultVisibleRows = 10

const groups = ['goals', 'rates', 'shooting', 'play', 'discipline'] as const

/** Who leads a league: goals and assists first, further lists when they are asked for. */
export function LeagueLeadersSection({ leagueCode, onNavigate }: {
  leagueCode: string
  onNavigate: (route: Route) => void
}) {
  const { t } = useI18n()
  const [group, setGroup] = useState<typeof groups[number]>('goals')
  return (
    <>
      <TabBar
        className="quickbar"
        buttonClass="chip"
        activeButtonClass="chip chip--active"
        ariaLabel={t.leaders.groupsLabel}
        options={groups.map(id => ({ id, label: t.leaders.groups[id] }))}
        active={group}
        onChange={setGroup}
      />
      {group === 'goals'
        ? <GoalsAndAssists leagueCode={leagueCode} onNavigate={onNavigate} />
        : <Boards key={group} leagueCode={leagueCode} group={group} onNavigate={onNavigate} />}
    </>
  )
}

function Boards({ leagueCode, group, onNavigate }: { leagueCode: string; group: BoardGroup; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const { data, loading, error, retry } = useFetch(`leaders/${leagueCode}/${group}`, signal => getLeaderBoards(leagueCode, group, signal))
  if (loading) {
    return (
      <div className="leaders-grid" aria-busy>
        <section className="panel"><Skeleton rows={8} /></section>
        <section className="panel"><Skeleton rows={8} /></section>
      </div>
    )
  }
  if (error || !data) {
    return (
      <section className="panel">
        <EmptyState icon={<TrophyIcon size={28} />} title={t.leaders.boardsUnavailable} hint={t.leagues.sourceBusy} onRetry={retry} />
      </section>
    )
  }
  return <BoardsView leagueCode={leagueCode} boards={data.boards} onNavigate={onNavigate} />
}

export function BoardsView({ leagueCode, boards, onNavigate }: { leagueCode: string; boards: readonly LeaderBoard[]; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const minMinutes = boards.find(board => board.minMinutes !== null)?.minMinutes ?? null
  return (
    <div className="leaders-view">
      <div className="leaders-grid">
        {boards.map(board => <BoardCard key={board.kind} leagueCode={leagueCode} board={board} onNavigate={onNavigate} />)}
      </div>
      <p className="panel__note leaders__note">
        {[
          t.leaders.boardNote,
          ...(minMinutes === null ? [] : [t.leaders.rateNote(minMinutes)]),
          ...(minMinutes !== null && boards.some(({ entries }) => entries.length > 0 && entries.length < 10) ? [t.leaders.rateCut] : []),
        ].join(' ')}
      </p>
    </div>
  )
}

function BoardCard({ leagueCode, board, onNavigate }: { leagueCode: string; board: LeaderBoard; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const title = t.leaders.boards[board.kind]
  const digits = board.minMinutes === null ? 0 : 2
  const inAll = board.kind === 'AssistsPer90' ? t.leaders.assistsInAll : t.leaders.goalsInAll
  return (
    <section className="leaders-card" aria-label={title}>
      <header className="leaders-card__head"><h3 className="leaders-card__title">{title}</h3></header>
      {board.entries.length === 0 ? (
        <p className="leaders-card__empty">{t.leaders.emptyCategory}</p>
      ) : (
        <ol className="leaders-list">
          {assignRanks(board.entries, entry => entry.value).map(({ item, rank }) => (
            <li key={item.playerId} className="leader-row leader-row--wide">
              <span className={rank === 1 ? 'leader-row__rank leader-row__rank--top' : 'leader-row__rank'}>{rank}</span>
              <PlayerAvatar photoUrl={item.photoUrl} name={item.playerName} size={36} />
              <div className="leader-row__player">
                <PlayerName leagueCode={leagueCode} playerId={item.playerId} name={item.playerName} />
                <div className="leader-row__sub">
                  <button type="button" className="leader-row__club" onClick={() => onNavigate({ view: 'team', leagueCode, teamId: item.team.id })}>
                    <TeamLogo team={item.team} size={15} />
                    <span>{item.team.shortName}</span>
                  </button>
                </div>
              </div>
              <span className="leader-row__meta">
                {item.total !== null && <span>{inAll(item.total)}</span>}
                {item.minutes !== null && <span>{t.leaders.minutes(item.minutes.toLocaleString(t.locale))}</span>}
              </span>
              <span className={rank === 1 ? 'leader-row__stat leader-row__stat--top' : 'leader-row__stat'}>
                {item.value.toLocaleString(t.locale, { minimumFractionDigits: digits, maximumFractionDigits: digits })}
              </span>
            </li>
          ))}
        </ol>
      )}
    </section>
  )
}

/**
 * League scoring and assist leaderboards (sourced from ESPN Core API, enriched with portraits).
 */
function GoalsAndAssists({ leagueCode, onNavigate }: {
  leagueCode: string
  onNavigate: (route: Route) => void
}) {
  const { t } = useI18n()
  const leaders = useFetch(`leaders/${leagueCode}`, signal => getLeagueLeaders(leagueCode, signal))

  if (leaders.loading) {
    return (
      <div className="leaders-grid" aria-busy>
        <section className="panel"><Skeleton rows={8} /></section>
        <section className="panel"><Skeleton rows={8} /></section>
      </div>
    )
  }

  if (leaders.error) {
    return (
      <section className="panel">
        <EmptyState icon={<TrophyIcon size={28} />} title={t.leaders.unavailable} hint={t.leagues.sourceBusy} onRetry={leaders.retry} />
      </section>
    )
  }

  const scorers = leaders.data?.scorers ?? []
  const assisters = leaders.data?.assisters ?? []

  if (scorers.length === 0 && assisters.length === 0) {
    return (
      <section className="panel">
        <EmptyState icon={<TrophyIcon size={28} />} title={t.leaders.noneLeague} />
      </section>
    )
  }

  return (
    <div className="leaders-view">
      <div className="leaders-grid">
        <LeagueLeadersCard
          title={t.leaders.topScorers}
          primaryLabel={t.leaders.goals}
          primaryTitle={t.leaders.goalsTitle}
          secondaryLabel={t.leaders.assists}
          secondaryTitle={t.leaders.assistsTitle}
          entries={scorers}
          kind="goals"
          leagueCode={leagueCode}
          onNavigate={onNavigate}
        />
        <LeagueLeadersCard
          title={t.leaders.topAssisters}
          primaryLabel={t.leaders.assists}
          primaryTitle={t.leaders.assistsTitle}
          secondaryLabel={t.leaders.goals}
          secondaryTitle={t.leaders.goalsTitle}
          entries={assisters}
          kind="assists"
          leagueCode={leagueCode}
          onNavigate={onNavigate}
        />
      </div>
      <p className="panel__note leaders__note">{t.leaders.seasonNoteLeague}</p>
    </div>
  )
}

function LeagueLeadersCard({
  title,
  primaryLabel,
  primaryTitle,
  secondaryLabel,
  secondaryTitle,
  entries,
  kind,
  leagueCode,
  onNavigate,
}: {
  title: string
  primaryLabel: string
  primaryTitle: string
  secondaryLabel: string
  secondaryTitle: string
  entries: readonly LeagueLeader[]
  kind: 'goals' | 'assists'
  leagueCode: string
  onNavigate: (route: Route) => void
}) {
  const { t } = useI18n()
  const [expanded, setExpanded] = useState(false)
  const ranked = useMemo(() => assignRanks(entries, e => e[kind]), [entries, kind])
  const visible = expanded ? ranked : ranked.slice(0, DefaultVisibleRows)
  const canToggle = ranked.length > DefaultVisibleRows

  return (
    <section className="leaders-card" aria-label={title}>
      <header className="leaders-card__head">
        <h3 className="leaders-card__title">{title}</h3>
        <span className="leaders-card__col" title={primaryTitle}>{primaryLabel}</span>
      </header>

      {ranked.length === 0 ? (
        <p className="leaders-card__empty">{t.leaders.emptyCategory}</p>
      ) : (
        <ol className="leaders-list">
          {visible.map(({ item, rank }) => {
            const primary = item[kind]
            const secondary = kind === 'goals' ? item.assists : item.goals
            return (
              <li key={item.playerId} className="leader-row">
                <span className={rank === 1 ? 'leader-row__rank leader-row__rank--top' : 'leader-row__rank'}>{rank}</span>
                <PlayerAvatar photoUrl={item.photoUrl} name={item.playerName} size={36} />
                <div className="leader-row__player">
                  <PlayerName leagueCode={leagueCode} playerId={item.playerId} name={item.playerName} />
                  <div className="leader-row__sub">
                    <button
                      type="button"
                      className="leader-row__club"
                      onClick={() => onNavigate({ view: 'team', leagueCode, teamId: item.team.id })}
                    >
                      <TeamLogo team={item.team} size={15} />
                      <span>{item.team.shortName}</span>
                    </button>
                  </div>
                </div>
                <span className="leader-row__meta">
                  {item.appearances > 0 && (
                    <span title={t.leaders.appsTitle}>{item.appearances} {t.leaders.apps}</span>
                  )}
                  <span title={secondaryTitle}>{secondary} {secondaryLabel}</span>
                </span>
                <span className={rank === 1 ? 'leader-row__stat leader-row__stat--top' : 'leader-row__stat'} title={primaryTitle}>
                  {primary}
                </span>
              </li>
            )
          })}
        </ol>
      )}

      {canToggle && (
        <button
          type="button"
          className="leaders-card__toggle"
          aria-expanded={expanded}
          onClick={() => setExpanded(prev => !prev)}
        >
          {expanded ? t.leaders.showLess : t.leaders.showAll(ranked.length)}
        </button>
      )}
    </section>
  )
}

/**
 * Club scoring and assist leaderboards derived from the already-prefetched squad cache (zero extra backend calls).
 */
export function ClubLeadersSection({ leagueCode, teamId }: {
  leagueCode: string
  teamId: string
}) {
  const { t } = useI18n()
  const squad = useFetch(`squad/${leagueCode}/${teamId}`, signal => getSquad(leagueCode, teamId, signal))
  const ranked = useMemo(
    () => (squad.data ? rankClubLeaders(squad.data.players, 10) : { scorers: [], assisters: [] }),
    [squad.data],
  )

  if (squad.loading) {
    return (
      <div className="leaders-grid" aria-busy>
        <section className="panel"><Skeleton rows={6} /></section>
        <section className="panel"><Skeleton rows={6} /></section>
      </div>
    )
  }

  if (squad.error) {
    return (
      <section className="panel">
        <EmptyState icon={<BarChartIcon size={28} />} title={t.squad.unavailable} onRetry={squad.retry} />
      </section>
    )
  }

  if (ranked.scorers.length === 0 && ranked.assisters.length === 0) {
    return (
      <section className="panel">
        <EmptyState icon={<BarChartIcon size={28} />} title={t.leaders.noneClub} />
      </section>
    )
  }

  return (
    <div className="leaders-view">
      <div className="leaders-grid">
        <ClubLeadersCard
          title={t.leaders.topScorers}
          primaryLabel={t.leaders.goals}
          primaryTitle={t.leaders.goalsTitle}
          secondaryLabel={t.leaders.assists}
          secondaryTitle={t.leaders.assistsTitle}
          entries={ranked.scorers}
          kind="goals"
          leagueCode={leagueCode}
        />
        <ClubLeadersCard
          title={t.leaders.topAssisters}
          primaryLabel={t.leaders.assists}
          primaryTitle={t.leaders.assistsTitle}
          secondaryLabel={t.leaders.goals}
          secondaryTitle={t.leaders.goalsTitle}
          entries={ranked.assisters}
          kind="assists"
          leagueCode={leagueCode}
        />
      </div>
      <p className="panel__note leaders__note">{t.squad.seasonNote}</p>
    </div>
  )
}

function ClubLeadersCard({
  title,
  primaryLabel,
  primaryTitle,
  secondaryLabel,
  secondaryTitle,
  entries,
  kind,
  leagueCode,
}: {
  title: string
  primaryLabel: string
  primaryTitle: string
  secondaryLabel: string
  secondaryTitle: string
  entries: readonly ClubLeader[]
  kind: 'goals' | 'assists'
  leagueCode: string
}) {
  const { t } = useI18n()

  return (
    <section className="leaders-card" aria-label={title}>
      <header className="leaders-card__head">
        <h3 className="leaders-card__title">{title}</h3>
        <span className="leaders-card__col" title={primaryTitle}>{primaryLabel}</span>
      </header>

      {entries.length === 0 ? (
        <p className="leaders-card__empty">{t.leaders.emptyCategory}</p>
      ) : (
        <ol className="leaders-list">
          {entries.map(entry => {
            const { player, rank, appearances, goals, assists } = entry
            const primary = kind === 'goals' ? goals : assists
            const secondary = kind === 'goals' ? assists : goals
            const subParts = [
              player.position ? t.positions[player.position] : null,
              player.jersey ? `#${player.jersey}` : null,
            ].filter(Boolean)

            return (
              <li key={player.id} className="leader-row">
                <span className={rank === 1 ? 'leader-row__rank leader-row__rank--top' : 'leader-row__rank'}>{rank}</span>
                <PlayerAvatar photoUrl={player.photoUrl} name={player.name} size={36} />
                <div className="leader-row__player">
                  <PlayerName leagueCode={leagueCode} playerId={player.id} name={player.name} />
                  {subParts.length > 0 && (
                    <div className="leader-row__sub">
                      <span className="leader-row__pos">{subParts.join(' · ')}</span>
                    </div>
                  )}
                </div>
                <span className="leader-row__meta">
                  {appearances > 0 && (
                    <span title={t.leaders.appsTitle}>{appearances} {t.leaders.apps}</span>
                  )}
                  <span title={secondaryTitle}>{secondary} {secondaryLabel}</span>
                </span>
                <span className={rank === 1 ? 'leader-row__stat leader-row__stat--top' : 'leader-row__stat'} title={primaryTitle}>
                  {primary}
                </span>
              </li>
            )
          })}
        </ol>
      )}
    </section>
  )
}
