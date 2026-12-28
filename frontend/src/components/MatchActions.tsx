import { useState } from 'react'
import { apiUrl } from '../api/base'
import type { Match, MatchEvent } from '../api/types'
import { useI18n } from '../i18n/useI18n'
import { lazyPage } from '../lazyPage'
import { say } from '../notice'
import { canPin, usePins } from '../pins'
import { isTimeSet } from '../time'
import { CalendarIcon, PinIcon, ShareIcon } from './Icons'

/** Only fetched when somebody shares a match. */
const ShareDialog = lazyPage(() => import('./ShareDialog').then(file => file.ShareDialog), message => message)

/** Added to the home screen of a phone, a page has no Back of the browser's: a file must not take the page's place. */
const isInstalled = () => window.matchMedia('(display-mode: standalone)').matches

/**
 * What can be done with a match besides reading about it: keep it at the top of its day's list, put it into the
 * calendar, share it.
 * @param isHidden Its score is hidden here, so what is shared mustn't show it either.
 */
export function MatchActions({ match, leagueName, events, isHidden }: {
  match: Match
  leagueName: string
  events: MatchEvent[]
  isHidden: boolean
}) {
  const { t } = useI18n()
  const { ids, toggle } = usePins()
  const [isSharing, setIsSharing] = useState(false)
  const isPinned = ids.has(match.id)
  const words = t.matchActions

  return (
    <div className="stadium__actions" role="group" aria-label={words.label}>
      {canPin(match) && (
        <button
          className="pill"
          aria-pressed={isPinned}
          title={words.pinTitle}
          onClick={() => {
            toggle(match)
            say(isPinned ? words.unpinned : words.pinned)
          }}
        >
          <PinIcon size={15} filled={isPinned} />{words.pin}
        </button>
      )}
      {match.status === 'Scheduled' && isTimeSet(match) && (
        <a
          className="pill"
          href={apiUrl(`/api/leagues/${encodeURIComponent(match.leagueCode)}/matches/${encodeURIComponent(match.id)}/calendar.ics`)}
          {...(isInstalled() && { target: '_blank', rel: 'noopener' })}
        >
          <CalendarIcon size={15} />{words.calendar}
        </a>
      )}
      <button className="pill" onClick={() => setIsSharing(true)}><ShareIcon size={15} />{words.share}</button>
      {isSharing && <ShareDialog match={match} leagueName={leagueName} events={events} isHidden={isHidden} onClose={() => setIsSharing(false)} />}
    </div>
  )
}
