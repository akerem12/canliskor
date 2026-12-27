// One secret, the app's session, kept where only this app can read it: encrypted with a key that never leaves the
// phone's key store. The plugin's stand-in for browsers would use localStorage, which any script on a page can read,
// so on the website this file refuses to work.

import { isNativeApp } from './app'

const Key = 'session'

async function storage() {
  if (!isNativeApp) throw new Error('There is no secure storage in a browser')
  // Loaded only in the app; the website never even fetches it.
  return (await import('@aparajita/capacitor-secure-storage')).SecureStorage
}

export async function readSecureSession(): Promise<string | null> {
  return (await storage()).getItem(Key)
}

export async function writeSecureSession(token: string | null): Promise<void> {
  const secure = await storage()
  await (token === null ? secure.removeItem(Key) : secure.setItem(Key, token))
}
