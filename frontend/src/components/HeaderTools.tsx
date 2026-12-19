import { otherLanguage } from '../i18n/language'
import { useI18n } from '../i18n/useI18n'
import { useTheme } from '../theme/useTheme'
import { MoonIcon, SunIcon } from './Icons'

/** The two switches in the header: language (English / Türkçe) and theme (dark / light). */
export function HeaderTools() {
  const { language, t, setLanguage } = useI18n()
  const { theme, toggle } = useTheme()
  const themeLabel = theme === 'dark' ? t.settings.toLight : t.settings.toDark

  return (
    <div className="tools">
      {/* Shows the language that is on; the hint, in the other language, says what a click does. */}
      <button
        className="tools__button"
        aria-label={t.settings.languageTitle}
        title={t.settings.languageTitle}
        onClick={() => setLanguage(otherLanguage(language))}
      >
        {t.settings.language}
      </button>
      <button className="tools__button tools__button--icon" aria-label={themeLabel} title={themeLabel} onClick={toggle}>
        {/* Shows the theme that is on: a moon in the dark, a sun in the light. */}
        {theme === 'dark' ? <MoonIcon size={16} /> : <SunIcon size={16} />}
      </button>
    </div>
  )
}
