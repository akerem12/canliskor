import { isNativeApp } from '../native/app'

/**
 * Whether "stay signed in" starts ticked: yes in the app and on a home screen, which are somebody's own phone; no in a
 * browser, which may be anybody's.
 */
export function rememberByDefault(): boolean {
  return isNativeApp
    || window.matchMedia('(display-mode: standalone)').matches
    || (navigator as Navigator & { standalone?: boolean }).standalone === true
}
