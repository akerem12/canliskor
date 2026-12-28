import { useContext, useState } from 'react'
import type { ReactNode } from 'react'
import { PlayerAvatar } from '../components/common'
import { DataSaverContext } from '../dataSaver'
import { driverName, isPhoto } from './f1'
import type { F1Driver, F1Image } from './types'

/** Shows the first picture that can be loaded, or the fallback, as always while data is saved. */
function FirstThatLoads({ images, render, fallback }: {
  images: F1Image[]
  render: (image: F1Image, onError: () => void) => ReactNode
  fallback: ReactNode
}) {
  const isSaving = useContext(DataSaverContext)
  const [failed, setFailed] = useState<ReadonlySet<string>>(() => new Set())
  const image = isSaving ? undefined : images.find(candidate => !failed.has(candidate.url))
  return image ? render(image, () => setFailed(before => new Set(before).add(image.url))) : fallback
}

/** A driver, in the race suit of today's team if they still race, or the initials without a picture. */
export function DriverPhoto({ driver, images = [], size, onlyCredited }: {
  driver: F1Driver
  images?: F1Image[]
  size: number
  /** What goes below a picture whose author must be named. */
  onlyCredited?: (pageUrl: string) => ReactNode
}) {
  return (
    <FirstThatLoads
      key={driver.id}
      images={images}
      fallback={<PlayerAvatar photoUrl={null} name={driverName(driver)} size={size} />}
      render={(image, onError) => (
        <Credited pageUrl={image.pageUrl} credit={onlyCredited}>
          <span className={image.pageUrl ? 'avatar-wrap f1-photo' : 'avatar-wrap f1-photo f1-photo--suit'} style={{ width: size, height: size }}>
            <img src={image.url} alt="" loading="lazy" referrerPolicy="no-referrer" onError={onError} />
          </span>
        </Credited>
      )}
    />
  )
}

/**
 * A constructor's logo, straight on the page; its initials without one.
 * @param size The height. It is wider than that, as most logos are.
 */
export function TeamLogo({ id, name, images = [], size, onlyCredited }: {
  id: string
  name: string
  images?: F1Image[]
  size: number
  onlyCredited?: (pageUrl: string) => ReactNode
}) {
  const box = { width: Math.round(size * 1.6), height: size }

  return (
    <FirstThatLoads
      key={id}
      images={images}
      fallback={<span className="f1-logo" style={box}><PlayerAvatar photoUrl={null} name={name} size={size} /></span>}
      render={(image, onError) => (
        <Credited pageUrl={image.pageUrl} credit={onlyCredited}>
          <span className={logoClass(image)} style={box}>
            <img className={image.darkUrl ? 'f1-logo__light' : undefined} src={image.url} alt="" loading="lazy" referrerPolicy="no-referrer" onError={onError} />
            {image.darkUrl && <img className="f1-logo__dark" src={image.darkUrl} alt="" loading="lazy" referrerPolicy="no-referrer" onError={onError} />}
          </span>
        </Credited>
      )}
    />
  )
}

/** Old logos often come on white, or in black: the style sheet makes the one vanish and the other light on a dark page. */
const logoClass = (image: F1Image) =>
  !image.pageUrl ? 'f1-logo' : isPhoto(image.url) ? 'f1-logo f1-logo--photo' : 'f1-logo f1-logo--blend'

function Credited({ pageUrl, credit, children }: { pageUrl: string | null; credit?: (pageUrl: string) => ReactNode; children: ReactNode }) {
  return credit && pageUrl ? <span className="f1-credited">{children}{credit(pageUrl)}</span> : children
}
