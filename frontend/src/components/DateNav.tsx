import { useI18n } from '../i18n/useI18n'
import { addDays, formatDayParts, istanbulToday } from '../time'
import { CalendarIcon, ChevronLeftIcon, ChevronRightIcon } from './Icons'

/** Mirrors MatchQueryService.MaxDaysAway on the backend. */
export const MaxDaysAway = 7

const offsets = Array.from({ length: 2 * MaxDaysAway + 1 }, (_, i) => i - MaxDaysAway)

interface Props {
  offset: number
  onChange: (offset: number) => void
}

/** ‹ Today, 27 Dec › : a day on or back with the arrows, any day of the two weeks from the browser's own list. */
export function DateNav({ offset, onChange }: Props) {
  const { t } = useI18n()
  const today = istanbulToday()
  const nameOf = (day: number) => {
    const { top, bottom } = formatDayParts(addDays(today, day), day, t)
    return `${top}, ${bottom}`
  }

  return (
    <nav className="daynav" aria-label={t.days.choose}>
      {offset !== 0 && <button className="daynav__today" onClick={() => onChange(0)}>{t.days.backToToday}</button>}
      <div className="daynav__box">
        <button className="daynav__arrow" onClick={() => onChange(offset - 1)} disabled={offset <= -MaxDaysAway} aria-label={t.days.previous}>
          <ChevronLeftIcon size={18} />
        </button>
        <span className="daynav__day">
          <CalendarIcon size={16} />
          <span aria-hidden>{nameOf(offset)}</span>
          <select className="daynav__select" aria-label={t.days.choose} value={offset} onChange={event => onChange(Number(event.target.value))}>
            {offsets.map(day => <option key={day} value={day}>{nameOf(day)}</option>)}
          </select>
        </span>
        <button className="daynav__arrow" onClick={() => onChange(offset + 1)} disabled={offset >= MaxDaysAway} aria-label={t.days.next}>
          <ChevronRightIcon size={18} />
        </button>
      </div>
    </nav>
  )
}
