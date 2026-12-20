import { useRef } from 'react'
import type { KeyboardEvent, ReactNode } from 'react'

export interface TabOption<T extends string> {
  id: T
  label: ReactNode
}

interface Props<T extends string> {
  options: readonly TabOption<T>[]
  active: T
  onChange: (next: T) => void
  onHover?: (id: T) => void
  ariaLabel: string
  className?: string
  buttonClass?: string
  activeButtonClass?: string
  idPrefix?: string
}

/**
 * Accessible WAI-ARIA tablist with roving tabindex and Left/Right/Home/End keyboard navigation.
 */
export function TabBar<T extends string>({
  options,
  active,
  onChange,
  onHover,
  ariaLabel,
  className = 'tabs',
  buttonClass = 'tab',
  activeButtonClass = 'tab tab--active',
  idPrefix,
}: Props<T>) {
  const buttonsRef = useRef<(HTMLButtonElement | null)[]>([])

  const onKeyDown = (index: number, e: KeyboardEvent<HTMLButtonElement>) => {
    let next = index
    if (e.key === 'ArrowRight') next = (index + 1) % options.length
    else if (e.key === 'ArrowLeft') next = (index - 1 + options.length) % options.length
    else if (e.key === 'Home') next = 0
    else if (e.key === 'End') next = options.length - 1
    else return

    e.preventDefault()
    onChange(options[next].id)
    buttonsRef.current[next]?.focus()
  }

  return (
    <div className={className} role="tablist" aria-label={ariaLabel}>
      {options.map((option, index) => {
        const selected = option.id === active
        return (
          <button
            key={option.id}
            ref={el => { buttonsRef.current[index] = el }}
            id={idPrefix ? `${idPrefix}-tab-${option.id}` : undefined}
            role="tab"
            type="button"
            aria-selected={selected}
            aria-controls={idPrefix ? `${idPrefix}-panel-${option.id}` : undefined}
            tabIndex={selected ? 0 : -1}
            className={selected ? activeButtonClass : buttonClass}
            onClick={() => onChange(option.id)}
            onPointerEnter={() => onHover?.(option.id)}
            onFocus={() => onHover?.(option.id)}
            onKeyDown={e => onKeyDown(index, e)}
          >
            {option.label}
          </button>
        )
      })}
    </div>
  )
}
