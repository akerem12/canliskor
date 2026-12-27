import { afterEach, expect, it, vi } from 'vitest'
import { askForToday, getDayOnce } from './firstDay'

afterEach(() => vi.unstubAllGlobals())

it('hands out the early answer once, for today only', async () => {
  const asked: string[] = []
  vi.stubGlobal('fetch', async (url: string) => {
    asked.push(url)
    return Response.json({ number: asked.length })
  })
  const { signal } = new AbortController()

  askForToday()
  expect(await getDayOnce(undefined, signal)).toEqual({ number: 1 })
  expect(await getDayOnce(undefined, signal)).toEqual({ number: 2 })

  // A link to another day: today's answer is of no use, and must not turn up minutes later as if it were new.
  askForToday()
  expect(await getDayOnce('2026-10-10', signal)).toEqual({ number: 4 })
  expect(await getDayOnce(undefined, signal)).toEqual({ number: 5 })
  expect(asked[3]).toContain('date=2026-10-10')
})
