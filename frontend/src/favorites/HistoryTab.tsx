import { useEffect, useState } from 'react'
import type { PastNotification } from '../alerts/history'
import { clearHistory, onHistoryChange, readHistory } from '../alerts/history'
import { EmptyState, Skeleton } from '../components/common'
import { BellIcon, ChevronRightIcon } from '../components/Icons'
import { useI18n } from '../i18n/useI18n'
import { isNativeApp } from '../native/app'
import { say } from '../notice'
import type { Route } from '../route'
import { routeFromSearch } from '../route'
import { formatMatchDate, formatTime } from '../time'
import { writeTabToUrl } from '../urlTab'

/** The match a notification is about, and the tab it opens on, e.g. the line-ups. */
function targetOf(url: string | null): { route: Route; tab: string | null } | null {
  if (url === null || !url.startsWith('/?')) return null
  const search = url.slice(1)
  const route = routeFromSearch(search)
  return route.view === 'match' ? { route, tab: new URLSearchParams(search).get('tab') } : null
}

/** The notifications this device got lately; see alerts/history.ts. */
export function NotificationHistory({ onNavigate }: { onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const [shown, setShown] = useState<PastNotification[] | null>(null)
  const words = t.favourites.history

  useEffect(() => {
    let isGone = false
    // Where there is no storage, there is nothing to list either.
    const read = () => void readHistory().catch(() => []).then(list => {
      if (!isGone) setShown(list)
    })
    read()
    const stop = onHistoryChange(read)
    return () => {
      isGone = true
      stop()
    }
  }, [])

  return (
    <section className="panel" aria-labelledby="past-notifications">
      <h3 className="panel__title" id="past-notifications">{words.title}</h3>
      {shown === null ? <Skeleton rows={4} height={48} />
        : shown.length === 0 ? <EmptyState icon={<BellIcon size={28} />} title={words.emptyTitle} hint={words.emptyHint} />
        : (
          <>
            <ul className="past">
              {shown.map(notification => <Past key={notification.key} notification={notification} onNavigate={onNavigate} />)}
            </ul>
            <button
              className="button button--center"
              onClick={() => {
                setShown([])
                void clearHistory()
                say(words.cleared)
              }}
            >
              {words.clear}
            </button>
          </>
        )}
      <p className="panel__note">{words.note}{isNativeApp && ` ${words.noteApp}`}</p>
    </section>
  )
}

function Past({ notification: { title, body, url, at }, onNavigate }: { notification: PastNotification; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const target = targetOf(url)
  const when = new Date(at).toISOString()
  const content = (
    <>
      <span className="past__text">
        <strong>{title}</strong>
        {body && <span>{body}</span>}
        <time dateTime={when}>{formatMatchDate(when, t)}, {formatTime(when)}</time>
      </span>
      {target && <ChevronRightIcon size={16} />}
    </>
  )

  return (
    <li>
      {target ? (
        <button
          className="past__item"
          onClick={() => {
            onNavigate(target.route)
            if (target.tab) writeTabToUrl(target.tab)
          }}
        >
          {content}
        </button>
      ) : <div className="past__item">{content}</div>}
    </li>
  )
}
