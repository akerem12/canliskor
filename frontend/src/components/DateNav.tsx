import { useI18n } from '../i18n/useI18n'
import { addDays, formatDayParts, istanbulToday } from '../time'
import { ChevronLeftIcon, ChevronRightIcon } from './Icons'

/** Mirrors MatchQueryService.MaxDaysAway on the backend. */
export const MaxDaysAway = 7

interface Props {
  offset: number
  onChange: (offset: number) => void
}

/** ‹ Day-2 · Yesterday · Today · Tomorrow · Day+2 › — 2-line editorial calendar tiles. */
export function DateNav({ offset, onChange }: Props) {
  const { t } = useI18n()
  const today = istanbulToday()
  const visible = [offset - 2, offset - 1, offset, offset + 1, offset + 2].filter(o => Math.abs(o) <= MaxDaysAway)

  return (
    <nav className="date-nav" aria-label={t.days.choose}>
      <button className="date-nav__arrow" onClick={() => onChange(offset - 1)} disabled={offset <= -MaxDaysAway} aria-label={t.days.previous}>
        <ChevronLeftIcon size={16} />
      </button>
      {visible.map(o => {
        const parts = formatDayParts(addDays(today, o), o, t)
        const isEdge = Math.abs(o - offset) === 2
        const className = [
          'date-nav__day',
          o === offset && 'date-nav__day--active',
          isEdge && 'date-nav__day--edge',
        ].filter(Boolean).join(' ')
        return (
          <button
            key={o}
            className={className}
            aria-current={o === offset ? 'date' : undefined}
            onClick={() => onChange(o)}
          >
            <span className="date-nav__top">{parts.top}</span>
            <span className="date-nav__bottom">{parts.bottom}</span>
          </button>
        )
      })}
      <button className="date-nav__arrow" onClick={() => onChange(offset + 1)} disabled={offset >= MaxDaysAway} aria-label={t.days.next}>
        <ChevronRightIcon size={16} />
      </button>
      {offset !== 0 && (
        <button className="date-nav__today" onClick={() => onChange(0)}>
          {t.days.backToToday}
        </button>
      )}
    </nav>
  )
}
