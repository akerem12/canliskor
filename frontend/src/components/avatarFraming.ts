export type PortraitKind = 'shoulders-cutout' | 'head-cutout' | 'fm-cutout' | 'photo'

/** Classifies a player or coach image URL so CSS applies the matching head-and-shoulders framing. */
export function portraitKind(url: string | null | undefined): PortraitKind {
  if (!url) return 'photo'
  const lower = url.toLowerCase()
  if (lower.includes('thesportsdb.com/')) return 'shoulders-cutout'
  if (lower.includes('pulse.ea.com/')) return 'head-cutout'
  if (lower.includes('images.fotmob.com/')) return 'fm-cutout'
  return 'photo'
}

export function isCutoutPortrait(kind: PortraitKind): boolean {
  return kind !== 'photo'
}
