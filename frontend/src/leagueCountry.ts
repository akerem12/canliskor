import superLigDark from './assets/super-lig-dark.svg'
import superLig from './assets/super-lig.svg'

// Domestic competitions carry their country in their code: "tur.1" is Türkiye's first tier, "bra.2" Brazil's second.
// Competitions across countries ("uefa.champions", "fifa.friendly") have none.

const Domestic = /^([a-z]{3})\.\d+$/

/** "tur.1" → "tur"; null for a competition across countries. */
export const leagueCountryCode = (leagueCode: string): string | null => Domestic.exec(leagueCode)?.[1] ?? null

/** "tur.1" → Türkiye's flag; null for a competition across countries. */
export function countryFlagUrl(leagueCode: string): string | null {
  const country = leagueCountryCode(leagueCode)
  return country ? `https://a.espncdn.com/i/teamlogos/countries/500/${country}.png` : null
}

/** The first domestic competition among these, in order: a club's own league. */
export const domesticLeague = (leagueCodes: Iterable<string>): string | null =>
  [...leagueCodes].find(code => leagueCountryCode(code) !== null) ?? null

export interface LeagueLogoSet {
  light: string
  dark: string
}

const EspnLeagueLogoBase = 'https://a.espncdn.com/i/leaguelogos/soccer'

// ESPN still has the Süper Lig's logo from 2019, with a sponsor it no longer has. This is the emblem in use since 2024,
// from Wikimedia Commons ("Trendyol Süper Lig logo dikey.svg", public domain there), without the lettering under it.
const ownLogos: Readonly<Record<string, LeagueLogoSet>> = {
  'tur.1': { light: superLig, dark: superLigDark },
}

// Competition code → ESPN official logo id. Every followed league is verified in both 500 and 500-dark.
const leagueLogoIds: Readonly<Record<string, { id: number; hasDark?: boolean }>> = {
  // Followed competitions (the Süper Lig's is above)
  'eng.1': { id: 23 },
  'esp.1': { id: 15 },
  'uefa.champions': { id: 2 },
  'uefa.europa': { id: 2310 },
  'uefa.europa.conf': { id: 20296 },
  'uefa.nations': { id: 2395 },
  'conmebol.libertadores': { id: 58 },
  'conmebol.sudamericana': { id: 1208 },
  'arg.1': { id: 1 },
  'bra.1': { id: 85 },
  'col.1': { id: 1543 },
  'chi.1': { id: 86 },
  'fifa.friendly': { id: 53 },
  // Extra major leagues & cups (club fixtures/match cards)
  'ger.1': { id: 10 },
  'ita.1': { id: 12 },
  'fra.1': { id: 9 },
  'eng.2': { id: 24 },
  'ned.1': { id: 11 },
  'por.1': { id: 14 },
  'sco.1': { id: 45 },
  'bel.1': { id: 6 },
  'usa.1': { id: 19 },
  'mex.1': { id: 22 },
  'ksa.1': { id: 2488 },
  'uefa.super_cup': { id: 1272 },
  'uefa.euro': { id: 74 },
  'fifa.world': { id: 4 },
  'eng.fa': { id: 40 },
  'eng.league_cup': { id: 41 },
  'esp.copa_del_rey': { id: 80 },
  'ger.dfb_pokal': { id: 2061 },
  'fra.coupe_de_france': { id: 182 },
  'ita.coppa_italia': { id: 2192, hasDark: false },
}

/** Official competition logo URLs for light and dark themes; null if unknown. */
export function leagueLogoUrls(leagueCode: string): LeagueLogoSet | null {
  const own = ownLogos[leagueCode]
  if (own) return own
  const entry = leagueLogoIds[leagueCode]
  if (!entry) return null
  const light = `${EspnLeagueLogoBase}/500/${entry.id}.png`
  const dark = entry.hasDark === false ? light : `${EspnLeagueLogoBase}/500-dark/${entry.id}.png`
  return { light, dark }
}
