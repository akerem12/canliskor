import { afterEach, describe, expect, it, vi } from 'vitest'
import { onDeviceChange, readDevice, writeDevice } from './deviceStorage'
import { stubDevice } from './testDevice'

afterEach(() => vi.unstubAllGlobals())

describe('what is kept on this device', () => {
  it('is stored, and everybody who shows it hears of a change', () => {
    const stored = stubDevice()
    const [heard, other] = [vi.fn(), vi.fn()]
    const stop = onDeviceChange('a', heard)
    onDeviceChange('b', other)

    expect(writeDevice('a', '1')).toBe(true)
    expect([readDevice('a'), stored.get('a')]).toEqual(['1', '1'])
    writeDevice('a', null)
    expect(stored.size).toBe(0)
    stop()
    writeDevice('a', '2')

    expect(heard).toHaveBeenCalledTimes(2)
    expect(other).not.toHaveBeenCalled()
  })

  it('still holds until the page is closed where nothing can be stored', () => {
    stubDevice(false)
    expect(readDevice('a')).toBeNull()
    expect(writeDevice('a', '1')).toBe(false)
    expect(readDevice('a')).toBe('1')
    writeDevice('a', null)
    expect(readDevice('a')).toBeNull()
  })
})
