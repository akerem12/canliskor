import { describe, expect, it } from 'vitest'
import { fittingUrl } from './pictureSize'

const crest = 'https://a.espncdn.com/i/teamlogos/soccer/500/432.png'

describe('fittingUrl', () => {
  it('asks ESPN for a small picture, sharp on any phone', () => {
    expect(fittingUrl(crest, 20)).toBe('https://a.espncdn.com/combiner/i?img=/i/teamlogos/soccer/500/432.png&w=80&h=80')
    expect(fittingUrl(crest, 34)).toContain('&w=160&h=160')
    expect(fittingUrl(crest, 80)).toContain('&w=240&h=240')
  })

  it('leaves large pictures and other sites alone', () => {
    expect(fittingUrl(crest, 200)).toBe(crest)
    for (const url of ['https://media.formula1.com/x.webp', 'https://a.espncdn.com/combiner/i?img=/i/x.png&w=80&h=80', '/logo.svg']) {
      expect(fittingUrl(url, 20)).toBe(url)
    }
  })
})
