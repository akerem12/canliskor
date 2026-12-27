import { createContext, useContext } from 'react'
import type { TransferOutcome } from './carryOver'
import type { Found } from './transfer'

export interface Transfer {
  /** What a guest kept on this device; null if that is nothing, or while nobody is signed in. */
  found: Found | null
  /** There is something nobody has been asked about yet. */
  asking: boolean
  running: boolean
  /** Agreed to, but the server hasn't confirmed it. It can be sent again without harm. */
  unfinished: boolean
  /** Why it didn't work, as a code (account.problems). */
  problem: string | null
  outcome: TransferOutcome | null
  start: () => void
  /** Asks again at the next visit. */
  later: () => void
  decline: () => void
  /** The report has been read. */
  close: () => void
}

const nothing = () => {}

export const TransferContext = createContext<Transfer>({
  found: null, asking: false, running: false, unfinished: false, problem: null, outcome: null,
  start: nothing, later: nothing, decline: nothing, close: nothing,
})

export const useTransfer = () => useContext(TransferContext)
