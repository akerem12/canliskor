import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { FavoritesProvider } from '../favorites/FavoritesProvider'
import { useFavorites } from '../favorites/useFavorites'
import type { Language } from '../i18n/language'
import { dictionaries } from '../i18n/language'
import { I18nContext } from '../i18n/useI18n'
import { useShowOdds } from '../oddsPreference'
import type { AccountPageName } from '../route'
import { stubDevice } from '../testDevice'
import { useTheme } from '../theme/useTheme'
import { AccountLanguage } from './AccountLanguage'
import { AccountButton } from './AccountButton'
import { nothingYet } from './accountData'
import { AccountPage } from './AccountPage'
import type { AuthState } from './authState'
import { PrivacyPage } from './PrivacyPage'
import { AccountProblem } from './AccountProblem'
import { TransferCard } from './TransferCard'
import type { Auth } from './useAuth'
import { AuthContext } from './useAuth'
import type { AccountDataValue } from './useAccountData'
import { AccountDataContext, guestData } from './useAccountData'
import type { Transfer } from './useTransfer'
import { TransferContext } from './useTransfer'

const guest: AuthState = { status: 'guest', notice: null }
const ada: AuthState = { status: 'authenticated', user: { key: 'a', email: 'ada@example.org', createdAt: '2026-12-26T10:00:00Z' } }

function show(page: React.ReactNode, auth: Partial<Auth>, language: Language = 'en') {
  vi.stubGlobal('window', { matchMedia: () => ({ matches: false }) })
  const value: Auth = { state: guest, available: true, canRegister: true, contactEmail: null, signedIn: () => {}, signedOut: () => {}, importing: () => {}, check: () => {}, ...auth }
  return renderToStaticMarkup(
    <I18nContext.Provider value={{ language, t: dictionaries[language], setLanguage: () => {} }}>
      <AuthContext.Provider value={value}>{page}</AuthContext.Provider>
    </I18nContext.Provider>,
  )
}

const accountPage = (page?: AccountPageName) => <AccountPage page={page} onNavigate={() => {}} onBack={() => {}} />
const button = <AccountButton active={false} onNavigate={() => {}} />
afterEach(() => vi.unstubAllGlobals())

describe('the account page', () => {
  it('shows neither a form nor an account before it is known who is there', () => {
    const waiting = show(accountPage(), { state: { status: 'initializing', failed: false } })
    expect(waiting).toContain('Checking whether you are signed in')
    expect(waiting).not.toContain('<form')
    expect(show(accountPage(), { state: { status: 'initializing', failed: true } })).toContain('Try again')
    expect(show(button, { state: { status: 'initializing', failed: false } })).not.toContain('Sign in')
  })

  it('has a form with fields a password manager knows', () => {
    const login = show(accountPage(), {})
    expect(login).toContain('autoComplete="username"')
    expect(login).toContain('autoComplete="current-password"')
    expect(login).not.toContain('checked=""')
    expect(show(accountPage('register'), {}, 'tr')).toContain('autoComplete="new-password"')
    // Every field has its label.
    expect(login.match(/<label class="field__label" for="([^"]+)"/g)).toHaveLength(2)
  })

  it('says why a session is gone', () => {
    expect(show(accountPage(), { state: { status: 'guest', notice: 'sessionEnded' } }, 'tr')).toContain('Oturumun sona erdi')
  })

  it('offers nothing that needs a mail while none can be sent', () => {
    const login = show(accountPage(), { canRegister: false })
    expect(login).toContain('no mail can be sent')
    expect(login).not.toContain('Forgot your password?')
    expect(show(accountPage('register'), { canRegister: false })).not.toContain('<form')
  })

  it('is not there on a server without accounts', () => {
    expect(show(accountPage(), { available: false })).toContain('There are no accounts on this server')
    expect(show(button, { available: false })).toBe('')
    expect(show(button, { state: ada })).toContain('My account')
  })

  it('asks for the link again when it was opened without one', () => {
    for (const page of ['verify', 'reset'] as const) {
      const text = show(accountPage(page), {})
      expect(text).toContain('needs the link from the mail')
      expect(text).not.toContain('<form')
    }
  })
})

describe('the privacy notice', () => {
  it('names whom to write to, or says that nobody is named yet', () => {
    const page = <PrivacyPage onBack={() => {}} />
    expect(show(page, { contactEmail: 'contact@example.org' }, 'tr')).toContain('contact@example.org')
    expect(show(page, {}, 'tr')).toContain('İletişim adresi henüz eklenmedi')
  })
})

describe('whose favourites and settings the site shows', () => {
  const Shown = () => {
    const { favorites, status } = useFavorites()
    return <>{status} {favorites.teams.map(team => team.name).join()} {useTheme().theme} {String(useShowOdds().showOdds)}</>
  }
  const page = (data: Partial<AccountDataValue>) => {
    const stored = stubDevice()
    stored.set('canliskor.favorites.v1', JSON.stringify({ teams: [{ teamId: '436', leagueCode: 'tur.1', name: 'Guest FC' }], leagues: [] }))
    stored.set('canliskor.theme.v1', 'light')
    stored.set('canliskor.odds.v1', 'on')
    return renderToStaticMarkup(
      <I18nContext.Provider value={{ language: 'en', t: dictionaries.en, setLanguage: () => {} }}>
        <AccountDataContext.Provider value={{ ...guestData, ...data }}>
          <AccountLanguage><FavoritesProvider><Shown /></FavoritesProvider></AccountLanguage>
        </AccountDataContext.Provider>
      </I18nContext.Provider>,
    )
  }
  const own = {
    ...nothingYet,
    favorites: { teams: [{ teamId: '432', leagueCode: 'tur.1', name: 'Account FC', logoUrl: null }, { teamId: '9', leagueCode: 'tur.1', name: '', logoUrl: null }], leagues: [], players: [] },
  }

  it('is this device’s for a guest, also while the server has not answered', () => {
    expect(page({})).toBe('ready Guest FC light true')
    expect(page({ settled: false })).toBe('ready Guest FC light true')
  })

  it('is the account’s alone while somebody is signed in', () => {
    expect(page({ mode: 'account', owner: 'a', data: own, theme: 'dark', showOdds: false, language: 'tr' })).toBe('ready Account FC,Takım dark false')
    // What the account has never chosen is as on this device.
    expect(page({ mode: 'account', owner: 'a', data: own })).toBe('ready Account FC,Team light true')
  })

  it('is nobody’s until it is known whose', () => {
    expect(page({ mode: 'waiting', settled: false, theme: 'dark' })).toBe('loading  dark true')
    expect(page({ mode: 'account', owner: 'a', failed: true })).toBe('failed  light true')
  })
})

describe('the question about what is on this device', () => {
  const found = {
    teams: [{ teamId: '1', leagueCode: 'tur.1', name: 'A', logoUrl: null }], leagues: [], players: [], damaged: 0, over: 0,
    matches: [{ match: { id: '1', leagueCode: 'tur.1', kickoff: '' }, preference: 'mute' as const }],
    preferences: { language: null, theme: null, showOdds: null },
  }
  const idle: Transfer = {
    found: null, asking: false, running: false, unfinished: false, problem: null, outcome: null,
    start: () => {}, later: () => {}, decline: () => {}, close: () => {},
  }
  const card = (transfer: Partial<Transfer>, always = false) =>
    show(<TransferContext.Provider value={{ ...idle, ...transfer }}><TransferCard always={always} /></TransferContext.Provider>, { state: ada }, 'tr')

  it('is not there without anything to ask about', () => {
    expect(card({}, true)).toBe('')
    expect(card({ found })).toBe('')
  })

  it('has the numbers and three answers; afterwards the account page still offers it', () => {
    const asking = card({ found, asking: true })
    expect(asking).toContain('1 takım, 1 maç ayarı')
    expect(asking.match(/<button/g)).toHaveLength(3)
    const quiet = card({ found }, true)
    expect(quiet).toContain('Hesabıma aktar')
    expect(quiet.match(/<button/g)).toHaveLength(1)
  })

  it('says how it went, with whatever could not be taken', () => {
    const outcome = { added: { teams: 2, leagues: 0, matches: 0, players: 1 }, left: [{ name: 'Fenerbahçe', reason: 'too_many' }, { name: '', reason: 'invalid_match' }], damaged: 3, over: 0 }
    const done = card({ outcome })
    expect(done).toContain('Hesabına eklendi: 2 takım, 1 oyuncu.')
    expect(done).toContain('Fenerbahçe: hesapta bunun için yer kalmadı')
    expect(done).toContain('Maç ayarı: kayıt okunamadı')
    expect(done).toContain('okunamayan kayıt: 3.')
    expect(card({ outcome: { ...outcome, added: { teams: 0, leagues: 0, matches: 0, players: 0 }, left: [], damaged: 0 } })).toContain('Eklenecek yeni bir şey')
  })

  it('can be finished when the server did not answer', () => {
    const waiting = card({ unfinished: true, problem: 'offline' })
    expect(waiting).toContain('Sunucuyla bağlantı yok')
    expect(waiting).toContain('hiçbir şey iki kez eklenmez')
    expect(waiting).toContain('Tekrar dene')
  })
})

describe('a change that could not be saved', () => {
  it('is said over the page', () => {
    const at = (problem: string | null) => show(
      <AccountDataContext.Provider value={{ ...guestData, problem }}><AccountProblem /></AccountDataContext.Provider>, { state: ada }, 'tr')
    expect(at(null)).toBe('')
    expect(at('too_many')).toContain('geri alındı')
  })
})
