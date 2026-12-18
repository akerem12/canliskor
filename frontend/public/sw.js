// The site's service worker. Its only job is notifications: the server pushes one (a kick-off reminder, line-ups
// announced, a goal), the browser wakes this file even when the site is closed, and it shows the notification and opens the
// match when it is tapped. It caches nothing, so it can never serve an old version of the site.

self.addEventListener('install', () => self.skipWaiting())
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()))

// The payload is written by the server (backend WebPushSender): { title, body, url, tag, icon }. The icon is the crest
// of the team the notification is about; Safari on the iPhone ignores it and always shows the site's own icon.
self.addEventListener('push', event => {
  let data = {}
  try {
    data = event.data ? event.data.json() : {}
  } catch {
    // Not ours or damaged: a plain notification is still better than the browser's "updated in the background".
  }

  event.waitUntil(
    self.registration.showNotification(data.title || 'CanlıSkor', {
      body: data.body || '',
      // The same tag replaces the earlier notification instead of adding a second one.
      tag: data.tag,
      icon: data.icon || '/icon-192.png',
      data: { url: data.url || '/' },
    }),
  )
})

self.addEventListener('notificationclick', event => {
  event.notification.close()
  // Only navigate to same-origin paths: ignore any external or malformed URL in a push payload.
  let url = self.location.origin + '/'
  try {
    const parsed = new URL(event.notification.data?.url || '/', self.location.origin)
    if (parsed.origin === self.location.origin) url = parsed.href
  } catch {
    // Malformed URL falls back to the home page.
  }

  event.waitUntil(
    (async () => {
      // A tab of the site that is already open is brought to the front and sent to the match; else a new one opens.
      const tabs = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
      for (const tab of tabs) {
        try {
          if (tab.url !== url && typeof tab.navigate === 'function') {
            await tab.navigate(url)
          }
          await tab.focus()
          return
        } catch {
          // A tab this worker doesn't control can't be navigated: try the next one.
        }
      }
      await self.clients.openWindow(url)
    })(),
  )
})
