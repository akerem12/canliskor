import { memo, useContext, useState } from 'react'
import type { ReactNode } from 'react'
import type { Team } from '../api/types'
import { DataSaverContext } from '../dataSaver'
import { useI18n } from '../i18n/useI18n'
import { countryFlagUrl, leagueLogoUrls } from '../leagueCountry'
import { fittingUrl } from '../pictureSize'
import { isCutoutPortrait, portraitKind } from './avatarFraming'
import { BallIcon, GlobeIcon } from './Icons'

/**
 * A crest, flag or logo, fetched no larger than it is shown. Should the small one be missing, the original is tried.
 * Nothing at all while data is saved: whoever has something to show instead asks for that before.
 * @param onBroken Neither can be had.
 */
export function Picture({ url, size, className, onBroken }: { url: string; size: number; className?: string; onBroken: () => void }) {
  const isSaving = useContext(DataSaverContext)
  const [missing, setMissing] = useState<string | null>(null)
  if (isSaving) return null

  const small = fittingUrl(url, size)
  const src = missing === small ? url : small
  return (
    <img
      className={className}
      src={src}
      alt=""
      width={size}
      height={size}
      loading="lazy"
      decoding="async"
      onError={() => (src === url ? onBroken() : setMissing(small))}
    />
  )
}

/** A team's crest. Without an image there is a plain grey shield of the same size, so rows stay aligned. */
export function TeamLogo({ team, size }: { team: Team; size: number }) {
  const isSaving = useContext(DataSaverContext)
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  const broken = failedUrl !== null && failedUrl === team.logoUrl

  return team.logoUrl && !broken && !isSaving
    ? <Picture className="logo" url={team.logoUrl} size={size} onBroken={() => setFailedUrl(team.logoUrl)} />
    : (
      <svg className="logo logo--none" width={size} height={size} viewBox="0 0 24 24" aria-hidden>
        <path d="M12 2.5 4.5 5v6.2c0 4.6 3 8.4 7.5 10.3 4.5-1.9 7.5-5.7 7.5-10.3V5z" />
      </svg>
    )
}

/** Official competition logo with dark/light theme assets; falls back to country flag, then a globe icon. */
export const LeagueLogo = memo(function LeagueLogo({ code, size = 18, className }: { code: string; size?: number; className?: string }) {
  const isSaving = useContext(DataSaverContext)
  const logos = isSaving ? null : leagueLogoUrls(code)
  const flagUrl = isSaving ? null : countryFlagUrl(code)
  const [failed, setFailed] = useState<ReadonlySet<string>>(() => new Set())
  const markFailed = (url: string) => setFailed(prev => (prev.has(url) ? prev : new Set(prev).add(url)))

  const darkOk = logos !== null && !failed.has(logos.dark)
  const lightOk = logos !== null && !failed.has(logos.light)
  const extra = className ? ` ${className}` : ''

  if (logos && (darkOk || lightOk)) {
    if (logos.light === logos.dark) {
      return <Picture className={`league-logo${extra}`} url={logos.light} size={size} onBroken={() => markFailed(logos.light)} />
    }

    return (
      <>
        {darkOk && <Picture className={`league-logo league-logo--dark${extra}`} url={logos.dark} size={size} onBroken={() => markFailed(logos.dark)} />}
        {lightOk && <Picture className={`league-logo league-logo--light${extra}`} url={logos.light} size={size} onBroken={() => markFailed(logos.light)} />}
      </>
    )
  }

  if (flagUrl && !failed.has(flagUrl)) {
    return <Picture className={`league-logo${extra}`} url={flagUrl} size={size} onBroken={() => markFailed(flagUrl)} />
  }

  return <GlobeIcon size={Math.max(12, size - 2)} className={`league-logo league-logo--icon${extra}`} />
})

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
  const isSaving = useContext(DataSaverContext)
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  const valid = Boolean(photoUrl && failedUrl !== photoUrl && !isSaving)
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

/** The site's mark, in the colour of the text around it. */
export function LogoMark() {
  return (
    <svg className="logo-mark" viewBox="0 0 38 34" fill="currentColor" aria-hidden>
      <path d="M0 18 10 4h27l-5 7H14l-4 6h6l-5 7H4Z" />
      <path d="M20 14h13L22 30H2l4-6h13l3-4h-6Z" />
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

/** Stands where a score would, for whoever hides them. */
export function HiddenScore() {
  const { t } = useI18n()
  return <><span aria-hidden>?</span><span className="visually-hidden">{t.spoilers.hidden}</span></>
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
