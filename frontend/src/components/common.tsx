import { useState } from 'react'
import type { ReactNode } from 'react'
import type { Team } from '../api/types'
import { useI18n } from '../i18n/useI18n'
import { countryFlagUrl, leagueLogoUrls } from '../leagueCountry'
import { isCutoutPortrait, portraitKind } from './avatarFraming'
import { BallIcon, GlobeIcon } from './Icons'

/** A team's crest. A missing or broken image gives a plain grey shield of the same size, so rows stay aligned. */
export function TeamLogo({ team, size }: { team: Team; size: number }) {
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  const broken = failedUrl !== null && failedUrl === team.logoUrl

  return team.logoUrl && !broken
    ? <img className="logo" src={team.logoUrl} alt="" width={size} height={size} loading="lazy" onError={() => setFailedUrl(team.logoUrl)} />
    : (
      <svg className="logo logo--none" width={size} height={size} viewBox="0 0 24 24" aria-hidden>
        <path d="M12 2.5 4.5 5v6.2c0 4.6 3 8.4 7.5 10.3 4.5-1.9 7.5-5.7 7.5-10.3V5z" />
      </svg>
    )
}

/** Official competition logo with dark/light theme assets; falls back to country flag, then a globe icon. */
export function LeagueLogo({ code, size = 18, className }: { code: string; size?: number; className?: string }) {
  const logos = leagueLogoUrls(code)
  const flagUrl = countryFlagUrl(code)
  const [failed, setFailed] = useState<ReadonlySet<string>>(() => new Set())
  const markFailed = (url: string) => setFailed(prev => (prev.has(url) ? prev : new Set(prev).add(url)))

  const darkOk = logos !== null && !failed.has(logos.dark)
  const lightOk = logos !== null && !failed.has(logos.light)
  const extra = className ? ` ${className}` : ''

  if (logos && (darkOk || lightOk)) {
    if (logos.light === logos.dark) {
      return (
        <img
          className={`league-logo${extra}`}
          src={logos.light}
          alt=""
          width={size}
          height={size}
          loading="lazy"
          onError={() => markFailed(logos.light)}
        />
      )
    }

    return (
      <>
        {darkOk && (
          <img
            className={`league-logo league-logo--dark${extra}`}
            src={logos.dark}
            alt=""
            width={size}
            height={size}
            loading="lazy"
            onError={() => markFailed(logos.dark)}
          />
        )}
        {lightOk && (
          <img
            className={`league-logo league-logo--light${extra}`}
            src={logos.light}
            alt=""
            width={size}
            height={size}
            loading="lazy"
            onError={() => markFailed(logos.light)}
          />
        )}
      </>
    )
  }

  if (flagUrl && !failed.has(flagUrl)) {
    return (
      <img
        className={`league-logo${extra}`}
        src={flagUrl}
        alt=""
        width={size}
        height={size}
        loading="lazy"
        onError={() => markFailed(flagUrl)}
      />
    )
  }

  return <GlobeIcon size={Math.max(12, size - 2)} className={`league-logo league-logo--icon${extra}`} />
}

function initialsOf(name: string): string {
  const parts = name.trim().split(/\s+/).filter(Boolean)
  if (parts.length === 0) return '?'
  if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase()
  return `${parts[0][0]}${parts[parts.length - 1][0]}`.toUpperCase()
}

/** Circular portrait photo for players & coaches, framed with head and shoulders and initials fallback. */
export function PlayerAvatar({ photoUrl, name, size = 34, className }: {
  photoUrl: string | null | undefined
  name: string
  size?: number
  className?: string
}) {
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  const valid = Boolean(photoUrl && failedUrl !== photoUrl)
  const kind = portraitKind(photoUrl)
  const classes = [
    'avatar-wrap',
    valid && isCutoutPortrait(kind) ? 'avatar-wrap--cutout' : '',
    className ?? '',
  ].filter(Boolean).join(' ')

  return (
    <span className={classes} style={{ width: size, height: size }}>
      {valid ? (
        <img
          className={`avatar__img avatar__img--${kind}`}
          src={photoUrl!}
          alt=""
          loading="lazy"
          referrerPolicy="no-referrer"
          onError={() => setFailedUrl(photoUrl ?? null)}
        />
      ) : (
        <span
          className="avatar__initials"
          style={{ fontSize: Math.max(10, Math.round(size * 0.34)) }}
          aria-hidden
        >
          {initialsOf(name)}
        </span>
      )}
    </span>
  )
}

/** The site's mark: a goal frame with a ball in the net. Frame and net take their colours from the theme. */
export function LogoMark() {
  return (
    <svg className="logo-mark" viewBox="0 0 120 120" aria-hidden>
      <path className="logo-mark__net" d="M40 30 V92 M60 30 V92 M80 30 V92 M18 52 H102 M18 72 H102" strokeWidth="2" />
      <path d="M18 94 V28 H102 V94" fill="none" stroke="currentColor" strokeWidth="7" strokeLinecap="round" strokeLinejoin="round" />
      <circle cx="66" cy="76" r="13" fill="#2BB673" />
    </svg>
  )
}

/**
 * An own goal: a greyed ball with an "OG" badge, so it can't be taken for a goal or a red card.
 * @param compact The badge alone, for the small marks next to a player on the pitch.
 */
export function OwnGoalMark({ compact = false, count = 1 }: { compact?: boolean; count?: number }) {
  const { t } = useI18n()

  return (
    <span className="own-goal" role="img" aria-label={t.lineups.ownGoal} title={t.lineups.ownGoal}>
      {!compact && <BallIcon size={14} className="own-goal__ball" />}
      <span className="own-goal__badge">{t.match.ownGoalShort}{count > 1 ? count : ''}</span>
    </span>
  )
}

/** Grey bars standing in for content that is on its way. */
export function Skeleton({ rows, height = 18 }: { rows: number; height?: number }) {
  return (
    <div className="skeleton-group" aria-hidden>
      {Array.from({ length: rows }, (_, i) => (
        <span key={i} className="skeleton" style={{ height, width: `${92 - ((i * 17) % 30)}%` }} />
      ))}
    </div>
  )
}

/** Shown where there is nothing to show: no data yet, none at all, or a failed load (then with a retry). */
export function EmptyState({ icon, title, hint, onRetry }: { icon: ReactNode; title: string; hint?: string; onRetry?: () => void }) {
  const { t } = useI18n()

  return (
    <div className="empty">
      <span className="empty__icon" aria-hidden>{icon}</span>
      <p className="empty__title">{title}</p>
      {hint && <p className="empty__hint">{hint}</p>}
      {onRetry && <button className="empty__retry" onClick={onRetry}>{t.common.tryAgain}</button>}
    </div>
  )
}
