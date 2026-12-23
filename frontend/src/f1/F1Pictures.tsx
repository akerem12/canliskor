import { useState } from 'react'
import { PlayerAvatar } from '../components/common'
import type { F1Driver } from './types'
import { driverName } from './f1'

/** A driver's photo, or the initials without one. */
export const DriverPhoto = ({ driver, url, size }: { driver: F1Driver; url: string | undefined; size: number }) =>
  <PlayerAvatar photoUrl={url} name={driverName(driver)} size={size} className="f1-photo" />

/**
 * A constructor's logo on white, as many are drawn in black; its initials without one.
 * @param size The height. It is wider than that, as most logos are.
 */
export function TeamLogo({ name, url, size }: { name: string; url: string | undefined; size: number }) {
  const box = { width: Math.round(size * 1.6), height: size }
  const [failedUrl, setFailedUrl] = useState<string | null>(null)
  if (!url || failedUrl === url) {
    return <span className="f1-logo f1-logo--none" style={box}><PlayerAvatar photoUrl={null} name={name} size={size} /></span>
  }

  return (
    <span className="f1-logo" style={box}>
      <img src={url} alt="" loading="lazy" referrerPolicy="no-referrer" onError={() => setFailedUrl(url)} />
    </span>
  )
}
