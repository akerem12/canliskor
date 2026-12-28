// Using little data: no crests, logos or photos, nothing fetched ahead, and what is asked for again and again is asked
// for less often. The live scores themselves are small and stay as they are.

import { createContext } from 'react'
import { readDevice, writeDevice } from './deviceStorage'
import { useStored } from './useStored'

export const DataSaverKey = 'canliskor.dataSaver.v1'

/** The browser's or the phone's own wish. Safari and Firefox don't tell. */
const systemSavesData = () =>
  typeof navigator !== 'undefined' && (navigator as { connection?: { saveData?: boolean } }).connection?.saveData === true

/** As chosen on this device; without a choice, as the phone or browser is set. */
export const savesData = (stored: string | null, bySystem: boolean): boolean => (stored === null ? bySystem : stored === 'on')

export const isSavingData = () => savesData(readDevice(DataSaverKey), systemSavesData())

export function useDataSaver() {
  const isOn = savesData(useStored(DataSaverKey), systemSavesData())
  return { isOn, toggle: () => writeDevice(DataSaverKey, isOn ? 'off' : 'on') }
}

/** For every picture of the page, of which there can be hundreds. */
export const DataSaverContext = createContext(false)

/** Saving data, what is asked for regularly waits this many times longer. */
const Patience = 3

export const politeWait = (ms: number) => (isSavingData() ? ms * Patience : ms)
