// The secret in a mailed link: "…&page=verify#token=…". It is taken out of the address as soon as the page has it, so
// it stays in neither the history nor a screenshot nor an address somebody copies.

import { useSyncExternalStore } from 'react'

let token: string | null = null
const listeners = new Set<() => void>()

/** @returns The token in an address's last part ("#token=…"), if it has one that could be real. */
export function tokenInHash(hash: string): string | null {
  return /^#token=([A-Za-z0-9_-]{43})$/.exec(hash)?.[1] ?? null
}

function takeFromAddress() {
  const found = tokenInHash(window.location.hash)
  if (!found) return
  token = found
  window.history.replaceState(window.history.state, '', window.location.pathname + window.location.search)
  for (const listener of listeners) listener()
}

/** Called before the first page is drawn. Another link opened in the same tab only changes the "#" part. */
export function watchForLinkToken() {
  takeFromAddress()
  window.addEventListener('hashchange', takeFromAddress)
}

/** Once used, or known to be no good. */
export function forgetLinkToken() {
  token = null
  for (const listener of listeners) listener()
}

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

export const useLinkToken = () => useSyncExternalStore(subscribe, () => token, () => token)
