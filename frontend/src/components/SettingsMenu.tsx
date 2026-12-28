import { useEffect, useId, useRef, useState } from 'react'
import type { Language } from '../i18n/language'
import { useI18n } from '../i18n/useI18n'
import type { ConnectionStatus } from '../live/liveSession'
import { useQuietHours } from '../alerts/quietHours'
import { useDataSaver } from '../dataSaver'
import { useShowOdds } from '../oddsPreference'
import type { Route } from '../route'
import { useHideScores } from '../spoilers'
import { useTheme } from '../theme/useTheme'
import { ConnectionBadge } from './ConnectionBadge'
import { BellIcon, ChevronRightIcon, MoonIcon, SettingsIcon, SunIcon } from './Icons'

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

/** @param hint What it does, where the label can't say it all. */
function Switch({ label, hint, isOn, onToggle }: { label: string; hint?: string; isOn: boolean; onToggle: () => void }) {
  const hintId = useId()
  return (
    <div className="menu__choice">
      <button className="switch" role="switch" aria-checked={isOn} aria-describedby={hint && hintId} onClick={onToggle}>
        {label}
        <span className="switch__track" aria-hidden><span className="switch__knob" /></span>
      </button>
      {hint && <p className="menu__hint" id={hintId}>{hint}</p>}
    </div>
  )
}

const hours = Array.from({ length: 24 }, (_, hour) => hour)

/** One end of the quiet hours. Both at the same hour would be none at all, so the other end's can't be picked. */
function HourPicker({ label, value, other, onPick }: { label: string; value: number; other: number; onPick: (hour: number) => void }) {
  return (
    <label className="menu__hour">
      <span>{label}</span>
      <select value={value} onChange={event => onPick(Number(event.target.value))}>
        {hours.map(hour => <option key={hour} value={hour} disabled={hour === other}>{`${hour}`.padStart(2, '0')}:00</option>)}
      </select>
    </label>
  )
}

function QuietHoursChoice() {
  const { t } = useI18n()
  const { from, to, isOn, change } = useQuietHours()
  return (
    <div className="menu__choice">
      <Switch label={t.settings.quietHours} hint={t.settings.quietHint} isOn={isOn} onToggle={() => change({ isOn: !isOn })} />
      {isOn && (
        <div className="menu__hours" role="group" aria-label={t.settings.quietHours}>
          <HourPicker label={t.settings.quietFrom} value={from} other={to} onPick={hour => change({ from: hour })} />
          <HourPicker label={t.settings.quietTo} value={to} other={from} onPick={hour => change({ to: hour })} />
        </div>
      )}
    </div>
  )
}

/** What is rarely changed: the language, what the lists show, how much data they take, when it stays quiet. And how the page is connected. */
export function SettingsMenu({ status, onNavigate }: { status: ConnectionStatus; onNavigate: (route: Route) => void }) {
  const { t, language, setLanguage } = useI18n()
  const { showOdds, toggle: toggleOdds } = useShowOdds()
  const hideScores = useHideScores()
  const dataSaver = useDataSaver()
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
          <Switch label={t.settings.odds} isOn={showOdds} onToggle={toggleOdds} />
          <Switch label={t.settings.hideScores} hint={t.settings.hideScoresHint} isOn={hideScores.isOn} onToggle={hideScores.toggle} />
          <Switch label={t.settings.saveData} hint={t.settings.saveDataHint} isOn={dataSaver.isOn} onToggle={dataSaver.toggle} />
          <QuietHoursChoice />
          <button
            className="menu__link"
            onClick={() => {
              setOpen(false)
              onNavigate({ view: 'favorites', tab: 'history' })
            }}
          >
            <BellIcon size={16} /><span>{t.settings.history}</span><ChevronRightIcon size={16} />
          </button>
          <div className="menu__status"><ConnectionBadge status={status} /></div>
        </div>
      )}
    </div>
  )
}
