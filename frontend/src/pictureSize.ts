// ESPN's crests, flags and competition logos are 500 pixels wide, 25 to 55 KB each, and a day's list shows a hundred of
// them at 20. The same server also hands them out smaller, at a tenth of that.

const Host = 'https://a.espncdn.com'
const Widths = [80, 160, 240]
/** Phones draw one CSS pixel with up to three of their own. */
const PixelRatio = 3

/** The same picture, just large enough to be sharp at this size; any other site's picture stays as it is. */
export function fittingUrl(url: string, size: number): string {
  const width = Widths.find(known => known >= size * PixelRatio)
  if (!width || !url.startsWith(`${Host}/i/`)) return url
  return `${Host}/combiner/i?img=${encodeURI(url.slice(Host.length))}&w=${width}&h=${width}`
}
