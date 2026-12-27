import { useCallback, useSyncExternalStore } from 'react'
import { onDeviceChange, readDevice } from './deviceStorage'

/** What is stored on this device under the key, always as it is now; see deviceStorage.ts. */
export function useStored(key: string): string | null {
  const subscribe = useCallback((listener: () => void) => onDeviceChange(key, listener), [key])
  const read = () => readDevice(key)
  return useSyncExternalStore(subscribe, read, read)
}
