import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import worker from '../../public/sw.js?raw'
import { stubDatabase } from '../testDatabase'
import { clearHistory, latestFirst, readHistory, remember } from './history'

const now = Date.parse('2026-12-28T12:00:00Z')
const Day = 24 * 60 * 60_000
const goal = { key: '77:event:1', title: 'Galatasaray 1 - 0 Fenerbahçe', body: "⚽ 23' Icardi", url: '/?league=tur.1&match=77' }

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'], now })
  stubDatabase()
})
afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('latestFirst', () => {
  it('lists the latest first, and nothing older than a week', () => {
    const at = (key: string, ago: number) => ({ ...goal, key, at: now - ago })
    expect(latestFirst([at('b', 2 * Day), at('old', 8 * Day), at('a', Day)], now).map(({ key }) => key)).toEqual(['a', 'b'])
  })

  it('leaves out what is damaged and more than fifty', () => {
    expect(latestFirst([null, 'x', { key: 'a' }, { ...goal, at: 'soon' }, { ...goal, url: 5, at: now }], now)).toEqual([])
    expect(latestFirst(Array.from({ length: 60 }, (_, i) => ({ ...goal, key: `${i}`, at: now - i })), now)).toHaveLength(50)
  })
})

describe('the notifications this device has shown', () => {
  it('are kept, a corrected one in the place of the first', async () => {
    await remember(goal)
    vi.setSystemTime(now + 60_000)
    await remember({ ...goal, body: "⚽ 23' Osimhen" })

    expect(await readHistory()).toEqual([{ ...goal, body: "⚽ 23' Osimhen", at: now + 60_000 }])
  })

  it('stay as old as they are, and keep their page, when the phone only names them again', async () => {
    await remember(goal)
    vi.setSystemTime(now + Day)
    await remember({ ...goal, url: null })

    expect(await readHistory()).toEqual([{ ...goal, at: now }])
  })

  it('are gone after a week and when they are cleared', async () => {
    const stores = stubDatabase()
    await remember(goal)
    vi.setSystemTime(now + 8 * Day)
    await remember({ ...goal, key: '78:start' })
    expect([...stores.get('notifications')!.keys()]).toEqual(['78:start'])

    await clearHistory()
    expect(await readHistory()).toEqual([])
  })

  it('do without a database: noting one down never fails', async () => {
    vi.stubGlobal('indexedDB', undefined)
    await expect(remember(goal)).resolves.toBeUndefined()
    await expect(clearHistory()).resolves.toBeUndefined()
  })
})

describe('the service worker', () => {
  const load = () => {
    const listeners: Record<string, (event: unknown) => void> = {}
    const showNotification = vi.fn(async () => {})
    const self = {
      addEventListener: (name: string, listener: (event: unknown) => void) => { listeners[name] = listener },
      registration: { showNotification }, location: { origin: 'https://example.org' }, clients: {}, skipWaiting: () => {},
    }
    new Function('self', worker)(self)
    const push = async (data: unknown) => {
      let done: Promise<unknown> = Promise.resolve()
      listeners.push({ data: { json: () => data }, waitUntil: (work: Promise<unknown>) => { done = work } })
      await done
    }
    return { push, showNotification }
  }
  const pushed = { title: goal.title, body: goal.body, url: goal.url, tag: goal.key, icon: null }

  it('notes down what it shows, so that the page can read it', async () => {
    const { push, showNotification } = load()
    await push(pushed)

    expect(showNotification).toHaveBeenCalledOnce()
    expect(await readHistory()).toEqual([{ ...goal, at: now }])
  })

  it('keeps as many and as long as the page does', async () => {
    const stores = stubDatabase()
    const { push } = load()
    for (let i = 0; i < 53; i++) {
      vi.setSystemTime(now + i)
      await push({ ...pushed, tag: `${i}` })
    }
    expect(stores.get('notifications')!.size).toBe(50)
    expect(stores.get('notifications')!.has('2')).toBe(false)

    vi.setSystemTime(now + 8 * Day)
    await push({ ...pushed, tag: 'later' })
    expect([...stores.get('notifications')!.keys()]).toEqual(['later'])
  })

  it('shows a notification also where nothing can be noted down, and notes down none without words', async () => {
    const { push, showNotification } = load()
    await push({})
    expect(await readHistory().catch(() => [])).toEqual([])

    vi.stubGlobal('indexedDB', undefined)
    await push(pushed)
    expect(showNotification).toHaveBeenCalledTimes(2)
  })
})
