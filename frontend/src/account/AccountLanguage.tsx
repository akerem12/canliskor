import type { ReactNode } from 'react'
import { useEffect, useMemo } from 'react'
import { dictionaries } from '../i18n/language'
import type { I18n } from '../i18n/useI18n'
import { I18nContext, useI18n } from '../i18n/useI18n'
import { useAccountData } from './useAccountData'

/** From here on the site is in the account's language, if somebody is signed in and has chosen one. */
export function AccountLanguage({ children }: { children: ReactNode }) {
  const device = useI18n()
  const { mode, language: own, change } = useAccountData()

  const value = useMemo<I18n>(() => {
    if (mode === 'guest') return device
    const language = own ?? device.language
    return { language, t: dictionaries[language], setLanguage: next => change({ kind: 'preferences', set: { language: next } }) }
  }, [mode, own, device, change])

  // Screen readers and the browser's own translation offer go by the page's language.
  useEffect(() => {
    document.documentElement.lang = value.language
  }, [value.language])

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>
}
