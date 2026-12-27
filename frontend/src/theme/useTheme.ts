import { useEffect } from 'react'
import { useAccountData } from '../account/useAccountData'
import { writeDevice } from '../deviceStorage'
import { useStored } from '../useStored'
import { initialTheme, otherTheme, themeColors, ThemeStorageKey } from './theme'

/** The site's theme, dark or light, applied to the whole page: the account's, else the one picked on this device. */
export function useTheme() {
  const { mode, theme: own, change } = useAccountData()
  const stored = useStored(ThemeStorageKey)
  const theme = own ?? initialTheme(stored)

  // The colours hang on this attribute (see index.css).
  useEffect(() => {
    document.documentElement.dataset.theme = theme
    document.querySelector('meta[name="theme-color"]')?.setAttribute('content', themeColors[theme])
  }, [theme])

  const toggle = () => {
    const next = otherTheme(theme)
    if (mode === 'guest') writeDevice(ThemeStorageKey, next)
    else change({ kind: 'preferences', set: { theme: next } })
  }

  return { theme, toggle }
}
