import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { MatchDetail, MatchMomentum, MomentumAction } from '../api/types'
import type { Language } from '../i18n/language'
import { dictionaries } from '../i18n/language'
import { I18nContext } from '../i18n/useI18n'
import { stubDevice } from '../testDevice'
import { match } from '../testMatch'
import { Momentum } from './Momentum'

const show = (content: React.ReactNode, language: Language = 'tr') => {
  stubDevice()
  return renderToStaticMarkup(<I18nContext.Provider value={{ language, t: dictionaries[language], setLanguage: () => {} }}>{content}</I18nContext.Provider>)
}

const shot: MomentumAction = { type: 'ShotOnTarget', side: 'Home', clock: "21'", player: null, isPenalty: false }
const momentum = (more: Partial<MatchMomentum> = {}): MatchMomentum => ({
  version: '1', source: 'Commentary', hasPossession: false, actions: [shot],
  halves: [{ after: 0, regular: 45, home: Array.from({ length: 30 }, (_, i) => (i === 20 ? 3 : 0)), away: Array.from({ length: 30 }, (_, i) => (i === 9 ? 1 : 0)) }], ...more,
})
const detail = (more: Partial<MatchDetail> = {}): MatchDetail => ({
  match: match('1', 'Live', { clock: "30'" }), events: [], stats: [{ type: 'Shots', home: 2, away: 1 }], lineups: null, info: null, previousMeetings: [], lastUpdatedUtc: '', momentum: momentum(), ...more,
})
const live = match('1', 'Live', { clock: "30'" })

afterEach(() => vi.unstubAllGlobals())

describe('the attack momentum', () => {
  it('has the home side above, the away side below, and the present minute', () => {
    const markup = show(<Momentum match={live} detail={detail()} />)
    expect(markup).toContain('Baskın Taraf')
    expect(markup).toContain('üstte Galatasaray, altta Fenerbahçe')
    expect(markup.match(/momentum__bar--Home/g)).toHaveLength(1)
    expect(markup.match(/momentum__bar--Away/g)).toHaveLength(1)
    expect(markup).toContain('momentum__now')
    expect(markup).toContain('Galatasaray %3, Fenerbahçe %3')
    expect(show(<Momentum match={match('1', 'Finished')} detail={detail()} />, 'en')).not.toContain('momentum__now')
  })

  it('keeps the present minute inside the chart and nothing else under it', () => {
    const [half] = momentum().halves
    const long = Array.from({ length: 49 }, () => 0)
    const markup = show(<Momentum match={live} detail={detail({ momentum: momentum({ halves: [{ ...half, home: long, away: long }, { ...half, after: 45, home: long, away: long }] }) })} />)
    const [, left, moved] = markup.match(/class="momentum__clock" style="left:([\d.]+%);transform:translateX\(-([\d.]+%)\)"/)!
    expect(left).toBe('100%')
    expect(moved).toBe(left)
    expect(markup).toMatch(/visibility:hidden">90&#x27;/)
    expect(markup).toMatch(/visibility:hidden">75&#x27;/)
    expect(markup).not.toMatch(/visibility:hidden">60&#x27;/)
  })

  it('explains itself and says what is not in it', () => {
    const markup = show(<Momentum match={live} detail={detail()} />, 'en')
    expect(markup).toContain('Attack Momentum')
    expect(markup).toMatch(/aria-expanded="false"/)
    expect(markup).toContain('Possession isn’t in it')
    expect(markup).toContain('version 1')
    expect(show(<Momentum match={live} detail={detail({ momentum: momentum({ hasPossession: true }) })} />, 'en')).toContain('The ball counts as well')
  })

  it('marks what nobody saw and says how much is known', () => {
    const [half] = momentum().halves
    const seen = <T,>(values: T[]) => values.map((value, i) => (i < 12 ? null : value))
    const markup = show(<Momentum match={live} detail={detail({ momentum: momentum({ source: 'Observed', halves: [{ ...half, home: seen(half.home), away: seen(half.away) }] }) })} />)
    expect(markup.match(/class="momentum__hatch"/g)).toHaveLength(1)
    expect(markup).toContain('Bilinmeyen dakikalar')
    expect(markup).toContain('Dakikası bilinen şut: 1 / 3.')
  })

  it('says why there is no chart, and says nothing before kickoff or if the match is off', () => {
    const none = detail({ momentum: null })
    expect(show(<Momentum match={match('1', 'Finished')} detail={none} />)).toContain('uydurma bir grafik çizmiyoruz')
    expect(show(<Momentum match={live} detail={none} />)).toContain('henüz bildirmedi')
    expect(show(<Momentum match={match('1')} detail={none} />)).toBe('')
    expect(show(<Momentum match={match('1', 'Postponed')} detail={none} />)).toBe('')
    // An older server doesn't know of it at all.
    expect(show(<Momentum match={live} detail={detail({ momentum: undefined })} />)).toBe('')
  })
})
