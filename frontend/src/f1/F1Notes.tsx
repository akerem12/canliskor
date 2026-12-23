import { useI18n } from '../i18n/useI18n'
import { formatMatchDate, formatTime } from '../time'
import type { F1Freshness } from './types'

/** Says so when the page shows the last known data because the source couldn't be reached. */
export function OutdatedNotice({ data }: { data: F1Freshness }) {
  const { t } = useI18n()
  if (!data.outdated) return null

  return (
    <p className="notice f1-outdated" role="status">
      {t.f1.outdated(`${formatMatchDate(data.lastUpdatedUtc, t)}, ${formatTime(data.lastUpdatedUtc)}`)}
    </p>
  )
}

/** The licence of the data (CC BY-NC-SA 4.0) asks for the source and the licence to be named wherever it is shown. */
export function SourceNote() {
  const { t } = useI18n()

  return (
    <p className="panel__note f1-source">
      {t.f1.source}{' '}
      <a href="https://github.com/jolpica/jolpica-f1" target="_blank" rel="noreferrer">Jolpica-F1</a>
      {' ('}
      <a href="https://creativecommons.org/licenses/by-nc-sa/4.0/" target="_blank" rel="noreferrer">CC BY-NC-SA 4.0</a>
      {'). '}
      {t.f1.unofficial}
    </p>
  )
}
