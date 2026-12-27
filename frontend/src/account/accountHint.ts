// A note on this device that somebody is signed in here. A reload then waits for the server instead of showing what a
// guest had here, and starts in the account's look. It holds no address, no id and nothing that opens anything, and it
// is gone with signing out.

import type { Language } from '../i18n/language'
import type { Theme } from '../theme/theme'
import { readDevice, writeDevice } from '../deviceStorage'

/** Also read by the script in index.html, for the theme. */
export const HintStorageKey = 'canliskor.account.v1'

export interface AccountHint {
  language: Language | null
  theme: Theme | null
}

export function parseHint(stored: string | null): AccountHint | null {
  if (stored === null) return null
  try {
    const { language, theme } = JSON.parse(stored) as Partial<Record<keyof AccountHint, unknown>>
    return {
      language: language === 'tr' || language === 'en' ? language : null,
      theme: theme === 'dark' || theme === 'light' ? theme : null,
    }
  } catch {
    // Whatever it says, somebody was signed in.
    return { language: null, theme: null }
  }
}

/** Written only when it says something new. */
export function writeHint(hint: AccountHint | null) {
  const text = hint && JSON.stringify({ language: hint.language, theme: hint.theme })
  if (readDevice(HintStorageKey) !== text) writeDevice(HintStorageKey, text)
}
