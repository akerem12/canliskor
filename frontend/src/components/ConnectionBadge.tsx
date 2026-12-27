import { useI18n } from '../i18n/useI18n'
import type { ConnectionStatus } from '../live/liveSession'
import { isStale } from '../live/liveSession'
import { formatTime } from '../time'
import { AlertTriangleIcon } from './Icons'

export function ConnectionBadge({ status }: { status: ConnectionStatus }) {
  const { t } = useI18n()

  return (
    <span className={`connection connection--${status}`}>
      <span className="connection__dot" aria-hidden />
      {t.connection[status]}
    </span>
  )
}

/**
 * Under the header as long as something is wrong with the connection; nothing at all otherwise.
 * @param asOf When the scores on the page were current, if there are any.
 */
export function ConnectionNotice({ status, asOf }: { status: ConnectionStatus; asOf: string | null }) {
  const { t } = useI18n()
  const isWrong = isStale(status) || status === 'polling'

  return (
    // Always there, so that a screen reader notices when something appears in it.
    <p className="linkbar" role="status">
      {isWrong && (
        <>
          <AlertTriangleIcon size={15} />
          <span>{t.connection[status]}{isStale(status) && asOf && ` · ${t.connection.asOf(formatTime(asOf))}`}</span>
        </>
      )}
    </p>
  )
}
