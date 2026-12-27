import { useAccountData } from './account/useAccountData'
import { writeDevice } from './deviceStorage'
import { useStored } from './useStored'

export const OddsStorageKey = 'canliskor.odds.v1'

/** Odds are hidden in the match list until the visitor switches them on. */
export const initialShowOdds = (stored: string | null): boolean => stored === 'on'

/** Whether the match list shows odds: as the account says, else as picked on this device. */
export function useShowOdds() {
  const { mode, showOdds: own, change } = useAccountData()
  const stored = useStored(OddsStorageKey)
  const showOdds = own ?? initialShowOdds(stored)

  const toggle = () => {
    if (mode === 'guest') writeDevice(OddsStorageKey, showOdds ? 'off' : 'on')
    else change({ kind: 'preferences', set: { showOdds: !showOdds } })
  }

  return { showOdds, toggle }
}
