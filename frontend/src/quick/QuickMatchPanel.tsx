import { Skeleton } from '../components/common'
import { lazyPage } from '../lazyPage'

/** The match in little room. Its code comes after the list's, which is what everybody came for. */
export const QuickMatchPanel = lazyPage(
  () => import('./QuickMatch').then(file => file.QuickMatch),
  content => <section className="quick__card"><div className="quick__body">{content ?? <Skeleton rows={6} height={34} />}</div></section>,
)
