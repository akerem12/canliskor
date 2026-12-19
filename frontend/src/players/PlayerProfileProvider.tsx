import { useCallback, useEffect, useId, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { getPlayer } from '../api/http'
import type { PlayerProfile } from '../api/types'
import { useFetch } from '../api/useFetch'
import { EmptyState, PlayerAvatar, Skeleton, TeamLogo } from '../components/common'
import { CloseIcon, UserIcon } from '../components/Icons'
import { TabBar } from '../components/TabBar'
import { useI18n } from '../i18n/useI18n'
import { competitionLabel, statLines, totalStats } from './playerStats'
import type { PlayerRef } from './usePlayerProfile'
import { PlayerProfileContext } from './usePlayerProfile'

/** Lets any player's name on any page open that player's profile, shown as a dialog over the page. */
export function PlayerProfileProvider({ children }: { children: ReactNode }) {
  const [player, setPlayer] = useState<PlayerRef | null>(null)
  const returnFocusRef = useRef<HTMLElement | null>(null)
  const open = useCallback((next: PlayerRef) => {
    const active = document.activeElement
    returnFocusRef.current = active instanceof HTMLElement && !active.closest('dialog') ? active : null
    setPlayer(next)
  }, [])
  const close = useCallback(() => {
    setPlayer(null)
    const target = returnFocusRef.current
    returnFocusRef.current = null
    if (target?.isConnected) target.focus()
  }, [])

  return (
    <PlayerProfileContext.Provider value={open}>
      {children}
      {player && <PlayerProfileDialog key={player.playerId} player={player} onClose={close} />}
    </PlayerProfileContext.Provider>
  )
}

/** A modal dialog: Esc or a click outside closes it. */
function PlayerProfileDialog({ player, onClose }: { player: PlayerRef; onClose: () => void }) {
  const { t } = useI18n()
  const titleId = useId()
  const dialogRef = useRef<HTMLDialogElement>(null)
  const backdropDown = useRef(false)
  const profile = useFetch(`player/${player.playerId}`, signal => getPlayer(player.leagueCode, player.playerId, signal))

  useEffect(() => {
    const dialog = dialogRef.current
    if (dialog && !dialog.open) dialog.showModal()
  }, [])

  const data = profile.data
  const subtitle = data && [data.jersey && `#${data.jersey}`, data.position && t.positions[data.position]].filter(Boolean).join(' · ')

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
          <PlayerAvatar photoUrl={data?.photoUrl ?? null} name={data?.name ?? player.name} size={56} />
          <div className="sheet__who">
            <h2 id={titleId} className="profile__name">{data?.name ?? player.name}</h2>
            {subtitle && <span>{subtitle}</span>}
            {data?.team && (
              <span className="profile__club">
                <TeamLogo team={data.team} size={18} />
                {data.team.name}
              </span>
            )}
            {data?.injuries?.some(item => item.isCurrent) && (
              <span className="profile__injured-badge">{t.player.injuredNow}</span>
            )}
          </div>
          <button className="sheet__close" onClick={() => dialogRef.current?.close()} aria-label={t.common.close}><CloseIcon size={16} /></button>
        </header>

        {profile.loading && <Skeleton rows={7} />}
        {profile.error && <EmptyState icon={<UserIcon size={28} />} title={t.player.cantLoad} onRetry={profile.retry} />}
        {data && <ProfileBody profile={data} />}
      </div>
    </dialog>
  )
}

function ProfileBody({ profile }: { profile: PlayerProfile }) {
  const { t } = useI18n()
  const tabIdPrefix = useId()
  // The first tab is everything added up; with a single competition that would only repeat it.
  const hasTotal = profile.competitions.length > 1
  const tabs = hasTotal
    ? [{ id: 'total', label: t.player.total, heading: t.player.allCompetitions, stats: totalStats(profile.competitions) }]
    : []
  for (const [index, c] of profile.competitions.entries()) {
    tabs.push({ id: `comp-${index}`, label: competitionLabel(c.name), heading: [c.name, c.teamName].filter(Boolean).join(' · '), stats: c })
  }
  const [picked, setPicked] = useState(0)
  const tab = tabs[picked]

  const nationality = profile.nationality && (
    <span className="profile__nation">
      {profile.flagUrl && <Flag url={profile.flagUrl} />}
      {profile.nationality}
    </span>
  )
  const facts: [string, ReactNode][] = []
  if (nationality) facts.push([t.player.nationality, nationality])
  if (profile.age !== null) facts.push([t.player.age, profile.age])
  if (profile.heightCm !== null) facts.push([t.player.height, `${profile.heightCm} cm`])
  if (profile.position) facts.push([t.player.position, t.positions[profile.position]])
  if (profile.preferredFoot) {
    const key = profile.preferredFoot.toLowerCase() as keyof typeof t.player.foot
    facts.push([t.player.preferredFoot, t.player.foot[key] ?? profile.preferredFoot])
  }
  if (profile.marketValue) facts.push([t.player.marketValue, profile.marketValue])
  if (profile.contractUntil) facts.push([t.player.contractUntil, profile.contractUntil])

  return (
    <>
      {facts.length > 0 && (
        <dl className="profile__facts">
          {facts.map(([label, value]) => (
            <div key={label}>
              <dt>{label}</dt>
              <dd>{value}</dd>
            </div>
          ))}
        </dl>
      )}

      <h3 className="detail__heading">{t.player.thisSeason}</h3>
      {tab ? (
        <>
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

          <div role="tabpanel" id={`${tabIdPrefix}-panel-${tab.id}`} aria-labelledby={`${tabIdPrefix}-tab-${tab.id}`}>
            <p className="profile__for">{tab.heading}</p>
            <dl className="profile__stats">
              {statLines(tab.stats).map(line => (
                <div key={line.key} className="profile__stat">
                  <dd>{line.value}</dd>
                  <dt>{t.player.stats[line.key]}</dt>
                </div>
              ))}
            </dl>
          </div>
          <p className="profile__note">{t.player.note}</p>
        </>
      ) : (
        <p className="sheet__empty">{t.player.noStats}</p>
      )}

      {profile.injuries && (
        <section className="injuries" aria-label={t.player.healthTitle}>
          <h3 className="detail__heading">{t.player.healthTitle}</h3>
          {profile.injuries.length === 0 ? (
            <p className="injuries__empty">{t.player.noInjuries}</p>
          ) : (
            <ul className="injuries__list">
              {profile.injuries.map((item, idx) => (
                <li
                  key={`${item.name}-${item.startDate ?? idx}`}
                  className={[
                    'injury',
                    item.isCurrent && 'injury--current',
                    item.isSuspension && 'injury--suspension',
                  ].filter(Boolean).join(' ')}
                >
                  <div className="injury__main">
                    <strong className="injury__name">{item.name}</strong>
                    <div className="injury__badges">
                      {item.isCurrent && <span className="injury__badge injury__badge--current">{t.player.ongoing}</span>}
                      {item.isSuspension && <span className="injury__badge">{t.player.suspended}</span>}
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
              ))}
            </ul>
          )}
        </section>
      )}
    </>
  )
}

function Flag({ url }: { url: string }) {
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  return failedUrl === url ? null : <img className="profile__flag" src={url} alt="" loading="lazy" onError={() => setFailedUrl(url)} />
}
