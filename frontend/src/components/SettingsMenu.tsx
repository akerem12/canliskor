import { useEffect, useId, useRef, useState } from 'react'
import type { Language } from '../i18n/language'
import { useI18n } from '../i18n/useI18n'
import type { ConnectionStatus } from '../live/liveSession'
import { useShowOdds } from '../oddsPreference'
import { useTheme } from '../theme/useTheme'
import { ConnectionBadge } from './ConnectionBadge'
import { MoonIcon, SettingsIcon, SunIcon } from './Icons'

/** Each language in its own words. */
const languageNames: readonly (readonly [Language, string])[] = [['tr', 'Türkçe'], ['en', 'English']]

export function ThemeButton() {
  const { t } = useI18n()
  const { theme, toggle } = useTheme()
  const label = theme === 'dark' ? t.settings.toLight : t.settings.toDark

  return (
    <button className="iconbutton" aria-label={label} title={label} onClick={toggle}>
      {/* Shows the theme a press leads to. */}
      {theme === 'dark' ? <SunIcon size={20} /> : <MoonIcon size={20} />}
    </button>
  )
}

/** What is rarely changed: the language, the odds in the list. And how the page is connected. */
export function SettingsMenu({ status }: { status: ConnectionStatus }) {
  const { t, language, setLanguage } = useI18n()
  const { showOdds, toggle: toggleOdds } = useShowOdds()
  const [open, setOpen] = useState(false)
  const panelId = useId()
  const rootRef = useRef<HTMLDivElement>(null)
  const buttonRef = useRef<HTMLButtonElement>(null)

  useEffect(() => {
    if (!open) return
    const onPointerDown = (event: PointerEvent) => {
      if (!rootRef.current?.contains(event.target as Node)) setOpen(false)
    }
    document.addEventListener('pointerdown', onPointerDown)
    return () => document.removeEventListener('pointerdown', onPointerDown)
  }, [open])

  return (
    <div
      ref={rootRef}
      className="menu"
      onKeyDown={event => {
        if (event.key !== 'Escape' || !open) return
        setOpen(false)
        buttonRef.current?.focus()
      }}
      onBlur={event => {
        // Tabbed on to the rest of the page.
        if (event.relatedTarget && !event.currentTarget.contains(event.relatedTarget)) setOpen(false)
      }}
    >
      <button
        ref={buttonRef}
        className="iconbutton"
        aria-label={t.settings.open}
        title={t.settings.open}
        aria-expanded={open}
        aria-controls={panelId}
        onClick={() => setOpen(value => !value)}
      >
        <SettingsIcon size={20} />
      </button>
      {open && (
        <div id={panelId} className="menu__panel" role="group" aria-label={t.settings.open}>
          <div className="menu__row" role="group" aria-label={t.settings.language}>
            <span className="menu__label">{t.settings.language}</span>
            <span className="segments">
              {languageNames.map(([code, name]) => (
                <button key={code} className="segments__item" lang={code} aria-pressed={language === code} onClick={() => setLanguage(code)}>
                  {name}
                </button>
              ))}
            </span>
          </div>
          <button className="switch" role="switch" aria-checked={showOdds} title={t.odds.toggleTitle} onClick={toggleOdds}>
            {t.settings.odds}
            <span className="switch__track" aria-hidden><span className="switch__knob" /></span>
          </button>
          <div className="menu__status"><ConnectionBadge status={status} /></div>
        </div>
      )}
    </div>
  )
}
