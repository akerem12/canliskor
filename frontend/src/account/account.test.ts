import { afterEach, describe, expect, it, vi } from 'vitest'
import { dictionaries } from '../i18n/language'
import { tokenInHash, watchForLinkToken } from './linkToken'
import { privacyText } from './privacyText'
import { checkEmail, checkNewPassword } from './validation'

describe('what is typed', () => {
  it.each(['ada@example.org', ' a.b+c@sub.example-site.co.uk '])('takes %j for an address', email => expect(checkEmail(email)).toBeNull())
  it.each(['', 'ada', 'ada@example', 'ada@@example.org', 'ada lovelace@example.org', 'adä@example.org'])('does not take %j for one', email => {
    expect(checkEmail(email)).toBe('invalid_email')
  })

  it('asks for the same of a password as the server', () => {
    expect(checkNewPassword('correct horse', 'ada@example.org')).toBeNull()
    expect(checkNewPassword('123456789')).toBe('password_too_short')
    expect(checkNewPassword('abcdefgh'.repeat(17))).toBe('password_too_long')
    expect(checkNewPassword('aaaabbbbaaaa')).toBe('password_too_simple')
    expect(checkNewPassword('Ada.Lovelace', 'ada.lovelace@example.org')).toBe('password_too_simple')
    expect(checkNewPassword('ada@example.org', 'Ada@example.org')).toBe('password_too_simple')
  })
})

describe('the token of a mailed link', () => {
  afterEach(() => vi.unstubAllGlobals())
  const token = 'aB3_-'.repeat(8) + 'xyz'

  it('is only taken if it looks like one', () => {
    expect(tokenInHash(`#token=${token}`)).toBe(token)
    expect(tokenInHash('')).toBeNull()
    expect(tokenInHash('#token=short')).toBeNull()
    expect(tokenInHash(`#token=${token}&x=1`)).toBeNull()
  })

  it('does not stay in the address', () => {
    const replaceState = vi.fn()
    vi.stubGlobal('window', {
      location: { pathname: '/', search: '?view=account&page=verify', hash: `#token=${token}` },
      history: { state: null, replaceState },
      addEventListener: vi.fn(),
    })
    watchForLinkToken()
    expect(replaceState).toHaveBeenCalledWith(null, '', '/?view=account&page=verify')
  })
})

describe('the words', () => {
  it('has something to say for every problem in both languages', () => {
    for (const { account } of Object.values(dictionaries)) {
      expect(Object.keys(account.problems)).toEqual(Object.keys(dictionaries.en.account.problems))
      expect(Object.values(account.problems).every(Boolean)).toBe(true)
    }
  })

  it('tells the same about privacy in both languages', () => {
    const shape = (language: 'tr' | 'en') => privacyText[language].sections.map(s => s.body.map(part => (typeof part === 'string' ? 'text' : part.length)))
    expect(shape('tr')).toEqual(shape('en'))
  })
})
