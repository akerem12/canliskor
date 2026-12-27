import type { ReactNode } from 'react'
import { useMemo } from 'react'
import { writeDevice } from '../deviceStorage'
import { useStored } from '../useStored'
import { dictionaries, initialLanguage, LanguageStorageKey } from './language'
import type { I18n } from './useI18n'
import { I18nContext } from './useI18n'

/**
 * Keeps the site's language on this device: English or Turkish, stored once the visitor has picked one. An account
 * brings its own; see AccountLanguage.
 */
export function I18nProvider({ children }: { children: ReactNode }) {
  const stored = useStored(LanguageStorageKey)
  const value = useMemo<I18n>(() => {
    const language = initialLanguage(stored, navigator.languages ?? [navigator.language])
    return { language, t: dictionaries[language], setLanguage: next => void writeDevice(LanguageStorageKey, next) }
  }, [stored])

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>
}
