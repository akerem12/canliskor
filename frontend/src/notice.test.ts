import { renderToStaticMarkup } from 'react-dom/server'
import { createElement } from 'react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { say, useNotice } from './notice'

const shown = () => renderToStaticMarkup(createElement(() => useNotice() ?? 'nothing'))

beforeEach(() => void vi.useFakeTimers())
afterEach(() => void vi.useRealTimers())

it('says something for a few seconds', () => {
  say('Notifications are blocked')
  expect(shown()).toBe('Notifications are blocked')
  vi.advanceTimersByTime(7_000)
  expect(shown()).toBe('nothing')
})

it('gives a new one its full time, and goes away when closed', () => {
  say('first')
  vi.advanceTimersByTime(6_000)
  say('second')
  vi.advanceTimersByTime(6_000)
  expect(shown()).toBe('second')
  say(null)
  expect(shown()).toBe('nothing')
})
