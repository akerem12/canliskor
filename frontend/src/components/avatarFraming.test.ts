import { describe, expect, it } from 'vitest'
import { isCutoutPortrait, portraitKind } from './avatarFraming'

describe('avatarFraming', () => {
  it('classifies TheSportsDB cutouts as shoulders-cutout', () => {
    const kind = portraitKind('https://r2.thesportsdb.com/images/media/player/cutout/lw0qcf1769177786.png')
    expect(kind).toBe('shoulders-cutout')
    expect(isCutoutPortrait(kind)).toBe(true)
  })

  it('classifies EA Sports FC PNGs as head-cutout', () => {
    expect(portraitKind('https://ratings-images-prod.pulse.ea.com/FC25/full/player-portraits/p232293.png?padding=0.7')).toBe('head-cutout')
    expect(isCutoutPortrait('head-cutout')).toBe(true)
  })

  it('classifies FotMob PNGs as fm-cutout', () => {
    const kind = portraitKind('https://images.fotmob.com/image_resources/playerimages/1504343.png')
    expect(kind).toBe('fm-cutout')
    expect(isCutoutPortrait(kind)).toBe(true)
  })

  it('classifies Transfermarkt photos and missing URLs as photo', () => {
    expect(portraitKind('https://img.a.transfermarkt.technology/portrait/big/401923-1.jpg')).toBe('photo')
    expect(portraitKind(null)).toBe('photo')
    expect(portraitKind(undefined)).toBe('photo')
    expect(portraitKind('')).toBe('photo')
    expect(isCutoutPortrait('photo')).toBe(false)
  })
})
