import { afterEach, describe, expect, it, vi } from 'vitest'
import { DataSaverKey, politeWait, savesData } from './dataSaver'
import { stubDevice } from './testDevice'

afterEach(() => vi.unstubAllGlobals())

describe('using little data', () => {
  it('goes by the phone until it is chosen here', () => {
    expect([savesData(null, false), savesData(null, true)]).toEqual([false, true])
    expect([savesData('off', true), savesData('on', false)]).toEqual([false, true])
  })

  it('asks less often for what is asked for regularly', () => {
    const stored = stubDevice()
    vi.stubGlobal('navigator', {})
    expect(politeWait(60_000)).toBe(60_000)
    vi.stubGlobal('navigator', { connection: { saveData: true } })
    expect(politeWait(60_000)).toBe(180_000)
    stored.set(DataSaverKey, 'off')
    expect(politeWait(60_000)).toBe(60_000)
  })
})
