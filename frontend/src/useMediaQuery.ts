import { useCallback, useSyncExternalStore } from 'react'

/** From this width on there is room for the match beside the list. The same figures are in index.css. */
export const PanelWidth = '(min-width: 956px)'
/** From this width on there is room for the leagues and teams too. */
export const SidebarWidth = '(min-width: 1121px)'

/** Whether the window fits this query, always as it is now. What isn't shown isn't built, so it asks for nothing either. */
export function useMediaQuery(query: string): boolean {
  const subscribe = useCallback((listener: () => void) => {
    const list = window.matchMedia(query)
    list.addEventListener('change', listener)
    return () => list.removeEventListener('change', listener)
  }, [query])
  return useSyncExternalStore(subscribe, () => window.matchMedia(query).matches, () => false)
}
