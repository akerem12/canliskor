import { useEffect, useState } from 'react'
import type { ComponentType, ReactNode } from 'react'
import { EmptyState, Skeleton } from './components/common'
import { AlertTriangleIcon } from './components/Icons'
import { useI18n } from './i18n/useI18n'
import { reloadForNewVersion } from './newVersion'

const asPage = (message: ReactNode) => (
  <main id="main-content" className="page">{message ?? <Skeleton rows={8} height={22} />}</main>
)

/**
 * A page whose code is only fetched when it is opened, or before that with `preload`. Unlike with React's own lazy() a
 * page that is there already is drawn at once, and one that couldn't be fetched can be asked for again.
 * @param frame What stands in its place until then, around the message if there is one.
 */
export function lazyPage<P extends object>(load: () => Promise<ComponentType<P>>, frame: (message: ReactNode) => ReactNode = asPage) {
  let loaded: ComponentType<P> | null = null
  let loading: Promise<void> | null = null

  const preload = (): Promise<void> => loading ??= load().then(
    page => { loaded = page },
    (error: unknown) => {
      loading = null
      throw error
    },
  )

  function LazyPage(props: P) {
    const { t } = useI18n()
    const [Page, setPage] = useState(() => loaded)
    const [failed, setFailed] = useState(false)

    useEffect(() => {
      if (Page || failed) return
      let isGone = false
      preload().then(
        () => { if (!isGone) setPage(() => loaded) },
        () => { if (!isGone && !reloadForNewVersion()) setFailed(true) },
      )
      return () => { isGone = true }
    }, [Page, failed])

    if (Page) return <Page {...props} />
    return frame(failed
      ? <EmptyState icon={<AlertTriangleIcon size={28} />} title={t.common.errorTitle} hint={t.errors.offline} onRetry={() => setFailed(false)} />
      : null)
  }

  return Object.assign(LazyPage, { preload: () => void preload().catch(() => {}) })
}
