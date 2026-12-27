import { createContext, useContext } from 'react'
import type { Language } from '../i18n/language'
import type { Theme } from '../theme/theme'
import type { AccountChange, AccountData } from './accountData'

export interface AccountDataValue {
  /**
   * Whose favourites and settings the site shows. "waiting": somebody was signed in here, and the server hasn't said yet
   * whether they still are; then neither theirs nor a guest's are shown.
   */
  mode: 'guest' | 'waiting' | 'account'
  /** False while a guest is only assumed, because the server hasn't answered. */
  settled: boolean
  /** Tells accounts apart; null without one. */
  owner: string | null
  /** Null for a guest, and until the account's has been loaded. */
  data: AccountData | null
  /** It couldn't be loaded; it is tried again. */
  failed: boolean
  /** Why the last change was undone, as a code (account.problems). */
  problem: string | null
  /** What the account has chosen, known a moment before the rest; null leaves it to the device. */
  language: Language | null
  theme: Theme | null
  showOdds: boolean | null
  change: (change: AccountChange) => void
  dismissProblem: () => void
  /** Asks the server for everything again. */
  refresh: () => Promise<void>
  /** Once every change made so far has reached the server, or has failed. */
  saved: () => Promise<void>
}

const done = async () => {}

/** What holds without a provider: a guest, whose things are on the device. */
export const guestData: AccountDataValue = {
  mode: 'guest', settled: true, owner: null, data: null, failed: false, problem: null, language: null, theme: null, showOdds: null,
  change: () => {}, dismissProblem: () => {}, refresh: done, saved: done,
}

export const AccountDataContext = createContext<AccountDataValue>(guestData)

/** The signed-in account's own data. Pages use useFavorites and the like, which take either this or the device's. */
export const useAccountData = () => useContext(AccountDataContext)
