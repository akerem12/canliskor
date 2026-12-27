import { useSyncExternalStore } from 'react'

const ShownMs = 7_000

let shown: string | null = null
let timer: ReturnType<typeof setTimeout> | undefined
const listeners = new Set<() => void>()

/** Says something on the page for a few seconds; null takes it away at once. */
export function say(text: string | null) {
  clearTimeout(timer)
  shown = text
  if (text !== null) timer = setTimeout(() => say(null), ShownMs)
  for (const listener of listeners) listener()
}

const subscribe = (listener: () => void) => {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}

export const useNotice = () => useSyncExternalStore(subscribe, () => shown, () => shown)
