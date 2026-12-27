// The page has one live connection (useLiveScores.ts). The account uses it too, to hear that something was changed on
// another device. The connection itself says nothing about who is signed in: this is where the two meet.

let connectionId: string | null = null
const idListeners = new Set<() => void>()
const changeListeners = new Set<() => void>()

const listen = (listeners: Set<() => void>) => (listener: () => void) => {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}

/** The server's name for the connection; null while there is none. A new one after every reconnect. */
export const getLiveConnection = () => connectionId

export function setLiveConnection(id: string | null) {
  if (id === connectionId) return
  connectionId = id
  for (const listener of idListeners) listener()
}

export const onLiveConnection = listen(idListeners)

/** The server says that the account was changed elsewhere, or that this page isn't signed in any more. */
export function announceAccountChange() {
  for (const listener of changeListeners) listener()
}

export const onAccountChange = listen(changeListeners)
