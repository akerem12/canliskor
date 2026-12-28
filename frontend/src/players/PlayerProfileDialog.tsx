import { useEffect, useId, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { TeamAlertsNotice } from '../alerts/AlertControls'
import { getPlayer } from '../api/http'
import type { AbsenceCategory, PlayerCompetitionStats, PlayerInjury, PlayerProfile } from '../api/types'
import { useFetch } from '../api/useFetch'
import { FavoriteButton } from '../favorites/FavoriteButton'
import { favoritePlayer } from '../favorites/favorites'
import type { FavoritePlayer } from '../favorites/followedPlayers'
import { allAlerts, isSilent } from '../favorites/followedPlayers'
import { PlayerAlertSettings, PlayerBell } from '../favorites/PlayerAlertSettings'
import { useFavorites } from '../favorites/useFavorites'
import { usePlayerDetails } from '../favorites/usePlayerDetails'
import { EmptyState, Picture, PlayerAvatar, Skeleton, TeamLogo } from '../components/common'
import { ChevronDownIcon, CloseIcon } from '../components/Icons'
import { TabBar } from '../components/TabBar'
import { useI18n } from '../i18n/useI18n'
import './player.css'
import { PlayerComparison, PlayerFormSection } from './PlayerFormSection'
import { competitionLabel, totalStats } from './playerStats'
import type { PlayerRef } from './usePlayerProfile'

/** A modal dialog: Esc or a click outside closes it. */
export function PlayerProfileDialog({ player, onClose }: { player: PlayerRef; onClose: () => void }) {
  const { t } = useI18n()
  const titleId = useId()
  const dialogRef = useRef<HTMLDialogElement>(null)
  const backdropDown = useRef(false)
  const profile = useFetch(`player/${player.playerId}`, signal => getPlayer(player.leagueCode, player.playerId, signal))
  const followed = favoritePlayer(useFavorites().favorites, player.playerId)

  useEffect(() => {
    const dialog = dialogRef.current
    if (dialog && !dialog.open) dialog.showModal()
  }, [])

  const data = profile.data
  const subtitle = data && [data.jersey && `#${data.jersey}`, data.position && t.positions[data.position]].filter(Boolean).join(' · ')
  const categoryOf = (item: PlayerInjury): AbsenceCategory => item.category ?? (item.isSuspension ? 'Absence' : 'Injury')
  const currentInjuries = (data?.injuries ?? []).filter(item => item.isCurrent && categoryOf(item) === 'Injury')
  const currentSuspensions = (data?.injuries ?? []).filter(
    item => item.isCurrent && (categoryOf(item) === 'RedCardSuspension' || categoryOf(item) === 'YellowCardSuspension'),
  )

  return (
    <dialog
      ref={dialogRef}
      className="sheet profile"
      aria-labelledby={titleId}
      onClose={onClose}
      onPointerDown={e => { backdropDown.current = e.target === e.currentTarget }}
      onClick={e => {
        if (backdropDown.current && e.target === e.currentTarget) dialogRef.current?.close()
        backdropDown.current = false
      }}
    >
      <div className="sheet__body">
        <header className="profile__top">
          <PlayerAvatar photoUrl={data?.photoUrl ?? null} name={data?.name ?? player.name} size={68} />
          <div className="sheet__who">
            <h2 id={titleId} className="profile__name">{data?.name ?? player.name}</h2>
            {subtitle && <span>{subtitle}</span>}
            {data?.team && (
              <span className="profile__club">
                <TeamLogo team={data.team} size={16} />
                {data.team.name}
              </span>
            )}
            {(currentInjuries.length > 0 || currentSuspensions.length > 0) && (
              <div className="profile__status-row">
                {currentInjuries.map((item, idx) => (
                  <span key={`inj-${idx}`} className="profile__status-badge profile__status-badge--injury">
                    {t.player.injuredNow} · {item.name}
                  </span>
                ))}
                {currentSuspensions.map((item, idx) => {
                  const isRed = categoryOf(item) === 'RedCardSuspension'
                  return (
                    <span
                      key={`sus-${idx}`}
                      className={isRed ? 'profile__status-badge profile__status-badge--red' : 'profile__status-badge profile__status-badge--yellow'}
                    >
                      <span className={isRed ? 'card card--red card--mini' : 'card card--yellow card--mini'} aria-hidden />
                      {item.competition ? t.player.suspendedIn(item.competition) : t.player.suspendedNow}
                    </span>
                  )
                })}
              </div>
            )}
          </div>
          <div className="profile__follow">
            <FavoriteButton
              player={{ playerId: player.playerId, leagueCode: player.leagueCode, name: data?.name ?? player.name, team: data?.team ?? null }}
              size="large"
            />
          </div>
          <button className="sheet__close" onClick={() => dialogRef.current?.close()} aria-label={t.common.close}><CloseIcon size={16} /></button>
        </header>

        {followed && <FollowedHere player={{ ...followed, name: data?.name ?? player.name }} />}

        {profile.loading && <Skeleton rows={7} />}
        {profile.error && <EmptyState icon={<CloseIcon size={24} />} title={t.player.cantLoad} onRetry={profile.retry} />}
        {data && <ProfileBody profile={data} foundIn={player.leagueCode} />}
      </div>
    </dialog>
  )
}

const nobody: never[] = []

/** What is sent about this player, now that they are followed. */
function FollowedHere({ player }: { player: FavoritePlayer }) {
  const { t } = useI18n()
  const { hasRatings } = usePlayerDetails(nobody)
  const [isOpen, setIsOpen] = useState(false)
  const settingsId = useId()
  const words = t.favourites.players
  return (
    <div className="profile__alerts">
      <div className="profile__alerts-row">
        <button className="profile__alerts-toggle" aria-expanded={isOpen} aria-controls={settingsId} onClick={() => setIsOpen(open => !open)}>
          <span>{words.settings}: {player.muted ? words.muted : words.chosen(player.alerts.length, allAlerts.length)}</span>
          <ChevronDownIcon size={15} className={isOpen ? 'followed__chevron followed__chevron--open' : 'followed__chevron'} />
        </button>
        <PlayerBell player={player} />
      </div>
      <div id={settingsId} hidden={!isOpen}>{isOpen && <PlayerAlertSettings player={player} hasRatings={hasRatings} />}</div>
      {/* Why nothing would arrive. Said here as well: a message at the foot of the page is behind this window. */}
      <TeamAlertsNotice count={isSilent(player) ? 0 : 1} />
    </div>
  )
}

type ModalSection = 'season' | 'form' | 'compare' | 'career' | 'health'

function ProfileBody({ profile, foundIn }: { profile: PlayerProfile; foundIn: string }) {
  const { t } = useI18n()
  const sectionIdPrefix = useId()

  const hasCareer = (profile.seasonHistory?.length ?? 0) > 0 || (profile.transfers?.length ?? 0) > 0
  const hasHealth = profile.injuries !== undefined && profile.injuries !== null

  const sectionOptions: { id: ModalSection; label: string }[] = [
    { id: 'season', label: t.player.tabs.season },
    { id: 'form', label: t.player.tabs.form },
    { id: 'compare', label: t.player.tabs.compare },
    ...(hasCareer ? [{ id: 'career' as const, label: t.player.tabs.career }] : []),
    ...(hasHealth ? [{ id: 'health' as const, label: t.player.tabs.health }] : []),
  ]
  const [section, setSection] = useState<ModalSection>('season')
  const [league, setLeague] = useState<string | null>(null)

  const nationality = profile.nationality && (
    <span className="profile__nation">
      {profile.flagUrl && <Flag url={profile.flagUrl} />}
      {profile.nationality}
    </span>
  )
  const bioItems: { label: string; value: ReactNode; accent?: boolean }[] = []
  if (nationality) bioItems.push({ label: t.player.nationality, value: nationality })
  if (profile.age !== null) bioItems.push({ label: t.player.age, value: profile.age })
  if (profile.heightCm !== null) bioItems.push({ label: t.player.height, value: `${profile.heightCm} cm` })
  if (profile.preferredFoot) {
    const key = profile.preferredFoot.toLowerCase() as keyof typeof t.player.foot
    bioItems.push({ label: t.player.preferredFoot, value: t.player.foot[key] ?? profile.preferredFoot })
  }
  if (profile.marketValue) bioItems.push({ label: t.player.marketValue, value: profile.marketValue, accent: true })
  if (profile.contractUntil) bioItems.push({ label: t.player.contractUntil, value: profile.contractUntil })

  return (
    <>
      {bioItems.length > 0 && (
        <dl className="profile__bio">
          {bioItems.map(item => (
            <div key={item.label} className={item.accent ? 'profile__bio-item profile__bio-item--accent' : 'profile__bio-item'}>
              <dt>{item.label}</dt>
              <dd>{item.value}</dd>
            </div>
          ))}
        </dl>
      )}

      <TabBar
        className="tabs profile__main-tabs"
        ariaLabel={t.player.thisSeason}
        options={sectionOptions}
        active={section}
        onChange={setSection}
        idPrefix={sectionIdPrefix}
      />

      {section === 'season' && <SeasonSection profile={profile} />}
      {section === 'form' && <PlayerFormSection profile={profile} foundIn={foundIn} league={league} onLeague={setLeague} />}
      {section === 'compare' && <PlayerComparison profile={profile} foundIn={foundIn} league={league} onLeague={setLeague} />}
      {section === 'career' && <CareerSection profile={profile} />}
      {section === 'health' && <HealthSection profile={profile} />}
    </>
  )
}

function SeasonSection({ profile }: { profile: PlayerProfile }) {
  const { t } = useI18n()
  const tabIdPrefix = useId()
  const hasTotal = profile.competitions.length > 1
  const tabs = hasTotal
    ? [{ id: 'total', label: t.player.total, heading: t.player.allCompetitions, stats: totalStats(profile.competitions) }]
    : []
  for (const [index, c] of profile.competitions.entries()) {
    tabs.push({ id: `comp-${index}`, label: competitionLabel(c.name), heading: [c.name, c.teamName].filter(Boolean).join(' · '), stats: c })
  }
  const [picked, setPicked] = useState(0)
  const tab = tabs[picked]

  if (!tab) {
    return <p className="sheet__empty">{t.player.noStats}</p>
  }

  return (
    <div>
      {tabs.length > 1 && (
        <TabBar
          className="quickbar profile__tabs"
          buttonClass="chip"
          activeButtonClass="chip chip--active"
          ariaLabel={t.player.competitions}
          options={tabs.map(item => ({ id: item.id, label: item.label }))}
          active={tab.id}
          onChange={id => setPicked(Math.max(0, tabs.findIndex(item => item.id === id)))}
          idPrefix={tabIdPrefix}
        />
      )}
      <p className="profile__for">{tab.heading}</p>
      <SeasonStatsView stats={tab.stats} />
      <p className="profile__note">{t.player.note}</p>
    </div>
  )
}

function SeasonStatsView({ stats }: { stats: PlayerCompetitionStats }) {
  const { t } = useI18n()
  const isGk = stats.saves !== null || stats.cleanSheets !== null || stats.goalsConceded !== null
  const apps = stats.substituteAppearances !== null ? stats.starts + stats.substituteAppearances : stats.starts
  const appsLabel = stats.substituteAppearances !== null ? t.player.stats.played : t.player.stats.starts

  const kpis: { label: string; value: number }[] = isGk
    ? [
        { label: appsLabel, value: apps },
        { label: t.player.stats.cleanSheets, value: stats.cleanSheets ?? 0 },
        { label: t.player.stats.saves, value: stats.saves ?? 0 },
        { label: t.player.stats.goalsConceded, value: stats.goalsConceded ?? 0 },
      ]
    : [
        { label: appsLabel, value: apps },
        { label: t.player.stats.goals, value: stats.goals },
        { label: t.player.stats.assists, value: stats.assists },
        { label: t.player.stats.shotsOnTarget, value: stats.shotsOnTarget },
      ]

  const appearanceRows: [string, number][] = [
    ...(stats.substituteAppearances !== null ? [[t.player.stats.played, apps] as [string, number]] : []),
    [t.player.stats.starts, stats.starts],
    ...(stats.substituteAppearances !== null ? [[t.player.stats.substituteAppearances, stats.substituteAppearances] as [string, number]] : []),
  ]

  const attackingRows: [string, number][] = [
    [t.player.stats.goals, stats.goals],
    [t.player.stats.assists, stats.assists],
    [t.player.stats.shots, stats.shots],
    [t.player.stats.shotsOnTarget, stats.shotsOnTarget],
    [t.player.stats.offsides, stats.offsides],
  ]

  const gkRows: [string, number][] = isGk
    ? [
        ...(stats.cleanSheets !== null ? [[t.player.stats.cleanSheets, stats.cleanSheets] as [string, number]] : []),
        ...(stats.saves !== null ? [[t.player.stats.saves, stats.saves] as [string, number]] : []),
        ...(stats.goalsConceded !== null ? [[t.player.stats.goalsConceded, stats.goalsConceded] as [string, number]] : []),
      ]
    : []

  const disciplineRows: [string, number][] = [
    [t.player.stats.yellowCards, stats.yellowCards],
    [t.player.stats.redCards, stats.redCards],
    [t.player.stats.foulsCommitted, stats.foulsCommitted],
    [t.player.stats.foulsSuffered, stats.foulsSuffered],
  ]

  const group = (title: string, rows: [string, number][]) =>
    rows.length > 0 && (
      <div className="profile__stat-group">
        <h4>{title}</h4>
        <dl>
          {rows.map(([label, value]) => (
            <div key={label} className="profile__stat-row">
              <dt>{label}</dt>
              <dd>{value}</dd>
            </div>
          ))}
        </dl>
      </div>
    )

  return (
    <>
      <div className="profile__kpis">
        {kpis.map(kpi => (
          <div key={kpi.label} className="profile__kpi">
            <strong>{kpi.value}</strong>
            <span>{kpi.label}</span>
          </div>
        ))}
      </div>
      <div className="profile__groups">
        {group(t.player.statGroups.appearances, appearanceRows)}
        {isGk && group(t.player.statGroups.goalkeeping, gkRows)}
        {(!isGk || stats.goals > 0 || stats.assists > 0 || stats.shots > 0) && group(t.player.statGroups.attacking, attackingRows)}
        {group(t.player.statGroups.discipline, disciplineRows)}
      </div>
    </>
  )
}

function CareerSection({ profile }: { profile: PlayerProfile }) {
  const { t } = useI18n()
  const seasons = profile.seasonHistory ?? []
  const transfers = profile.transfers ?? []

  if (seasons.length === 0 && transfers.length === 0) {
    return <p className="sheet__empty">{t.player.noCareerData}</p>
  }

  return (
    <div className="career">
      {seasons.length > 0 && (
        <section className="career__block">
          <h3 className="detail__heading">{t.player.previousSeasons}</h3>
          <div className="table-wrap">
            <table className="career-table">
              <thead>
                <tr>
                  <th className="career-table__season">{t.player.seasonCol}</th>
                  <th>{t.player.appsCol}</th>
                  <th>{t.player.startsCol}</th>
                  <th>{t.player.goalsCol}</th>
                  <th>{t.player.assistsCol}</th>
                </tr>
              </thead>
              <tbody>
                {seasons.map(row => (
                  <tr key={row.season}>
                    <td className="career-table__season">{row.season}</td>
                    <td>{row.appearances}</td>
                    <td>{row.starts}</td>
                    <td className={row.goals > 0 ? 'career-table__hi' : undefined}>{row.goals}</td>
                    <td className={row.assists > 0 ? 'career-table__hi' : undefined}>{row.assists}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      )}

      {transfers.length > 0 && (
        <section className="career__block">
          <h3 className="detail__heading">{t.player.clubHistory}</h3>
          <ul className="transfers">
            {transfers.map((tr, idx) => (
              <li key={`${tr.date ?? tr.season ?? idx}-${tr.toClub ?? ''}`} className="transfer">
                <div className="transfer__clubs">
                  <ClubChip name={tr.fromClub} logoUrl={tr.fromClubLogoUrl} />
                  <span className="transfer__arrow" aria-hidden>→</span>
                  <ClubChip name={tr.toClub} logoUrl={tr.toClubLogoUrl} bold />
                </div>
                <div className="transfer__meta">
                  <span>{[tr.season, tr.date].filter(Boolean).join(' · ')}</span>
                  <span className={tr.isLoan ? 'transfer__fee transfer__fee--loan' : 'transfer__fee'}>
                    {tr.fee ?? (tr.isLoan ? t.player.loan : t.player.freeTransfer)}
                  </span>
                </div>
              </li>
            ))}
          </ul>
        </section>
      )}
    </div>
  )
}

function ClubChip({ name, logoUrl, bold = false }: { name: string | null; logoUrl: string | null; bold?: boolean }) {
  const [failed, setFailed] = useState<string | null>(null)
  const label = name ?? '—'
  return (
    <span className={bold ? 'transfer__club transfer__club--bold' : 'transfer__club'}>
      {logoUrl && failed !== logoUrl && (
        <Picture url={logoUrl} size={16} onBroken={() => setFailed(logoUrl)} />
      )}
      <span>{label}</span>
    </span>
  )
}

function HealthSection({ profile }: { profile: PlayerProfile }) {
  const { t } = useI18n()
  const items = profile.injuries ?? []

  if (items.length === 0) {
    return <p className="injuries__empty">{t.player.noInjuries}</p>
  }

  const categoryOf = (item: PlayerInjury): AbsenceCategory => item.category ?? (item.isSuspension ? 'Absence' : 'Injury')
  const physicalInjuries = items.filter(item => categoryOf(item) === 'Injury')
  const suspensions = items.filter(item => categoryOf(item) !== 'Injury')

  const renderItem = (item: PlayerInjury, idx: number) => {
    const cat = categoryOf(item)
    const isRed = cat === 'RedCardSuspension'
    const isYellow = cat === 'YellowCardSuspension'
    return (
      <li
        key={`${cat}-${item.name}-${item.startDate ?? idx}`}
        className={[
          'injury',
          item.isCurrent && (isYellow ? 'injury--current-yellow' : 'injury--current'),
        ].filter(Boolean).join(' ')}
      >
        <div className="injury__main">
          <div className="injury__title-row">
            {isRed && <span className="card card--red card--mini" role="img" aria-label={t.player.redCardSuspension} />}
            {isYellow && <span className="card card--yellow card--mini" role="img" aria-label={t.player.yellowCardSuspension} />}
            <strong className="injury__name">{item.name}</strong>
          </div>
          <div className="injury__badges">
            {item.competition && <span className="injury__comp">{item.competition}</span>}
            {item.isCurrent && (
              <span className={isYellow ? 'injury__badge injury__badge--yellow' : 'injury__badge injury__badge--current'}>
                {t.player.ongoing}
              </span>
            )}
          </div>
        </div>
        <div className="injury__meta">
          {(item.startDate || item.endDate) && (
            <span>{item.startDate ?? '?'} – {item.endDate ?? t.player.ongoing}</span>
          )}
          {item.duration && <span>{item.duration}</span>}
          {item.gamesMissed != null && item.gamesMissed > 0 && (
            <span>{t.player.gamesMissed(item.gamesMissed)}</span>
          )}
        </div>
      </li>
    )
  }

  return (
    <div className="health-groups">
      {suspensions.length > 0 && (
        <section>
          <h3 className="detail__heading">{t.player.suspensionsHeading}</h3>
          <ul className="injuries__list">{suspensions.map(renderItem)}</ul>
        </section>
      )}
      {physicalInjuries.length > 0 && (
        <section>
          <h3 className="detail__heading">{t.player.injuriesHeading}</h3>
          <ul className="injuries__list">{physicalInjuries.map(renderItem)}</ul>
        </section>
      )}
    </div>
  )
}

function Flag({ url }: { url: string }) {
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  return failedUrl === url ? null : <Picture className="profile__flag" url={url} size={18} onBroken={() => setFailedUrl(url)} />
}
