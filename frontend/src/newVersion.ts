const StorageKey = 'canliskor.reloadedAt'
const NotAgainForMs = 60_000

/**
 * A page left open keeps the names of the files it was made with, and an update of the site takes those away. So when a
 * file can't be fetched, the page is loaded anew, once: the address already names what was to be opened.
 * @returns False if that wouldn't help: there is no network, or it was tried a moment ago.
 */
export function reloadForNewVersion(): boolean {
  if (!navigator.onLine) return false
  try {
    if (Date.now() - Number(sessionStorage.getItem(StorageKey) ?? 0) < NotAgainForMs) return false
    sessionStorage.setItem(StorageKey, String(Date.now()))
  } catch {
    // Without a storage nothing would stop it from reloading for ever.
    return false
  }
  window.location.reload()
  return true
}
