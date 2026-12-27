import { describe, expect, it } from 'vitest'
import { leagueLogoUrls } from './leagueCountry'

const followedLeagues = [
  'tur.1',
  'eng.1',
  'esp.1',
  'uefa.champions',
  'uefa.europa',
  'uefa.europa.conf',
  'uefa.nations',
  'conmebol.libertadores',
  'conmebol.sudamericana',
  'arg.1',
  'bra.1',
  'col.1',
  'chi.1',
  'fifa.friendly',
]

describe('leagueLogoUrls', () => {
  it('returns light and dark official logo URLs for all followed competitions', () => {
    for (const code of followedLeagues.filter(code => code !== 'tur.1')) {
      const urls = leagueLogoUrls(code)
      expect(urls, code).not.toBeNull()
      expect(urls!.light).toMatch(/^https:\/\/a\.espncdn\.com\/i\/leaguelogos\/soccer\/500\/\d+\.png$/)
      expect(urls!.dark).toMatch(/^https:\/\/a\.espncdn\.com\/i\/leaguelogos\/soccer\/500-dark\/\d+\.png$/)
    }
  })

  it("has the Süper Lig's present logo in the app itself, one for each theme", () => {
    const urls = leagueLogoUrls('tur.1')
    // Small enough for the build to put it into the script: no request, and nothing the CSP would have to allow.
    expect(urls!.light).toMatch(/^data:image\/svg\+xml/)
    expect(urls!.dark).toMatch(/^data:image\/svg\+xml/)
    expect(urls!.dark).not.toBe(urls!.light)
  })

  it('uses the light variant as dark fallback for competitions without a dark asset', () => {
    const urls = leagueLogoUrls('ita.coppa_italia')
    expect(urls).toEqual({
      light: 'https://a.espncdn.com/i/leaguelogos/soccer/500/2192.png',
      dark: 'https://a.espncdn.com/i/leaguelogos/soccer/500/2192.png',
    })
  })

  it('returns null for unknown competition codes', () => {
    expect(leagueLogoUrls('unknown.99')).toBeNull()
  })
})
