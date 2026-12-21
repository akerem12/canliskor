import { describe, expect, it } from 'vitest'
import { standingsZoneColor } from './standingsZones'

describe('standingsZoneColor', () => {
  it('maps Champions League, Europa League, and Conference League labels to blue, orange, and green', () => {
    expect(standingsZoneColor('Champions League', '#81d6ac')).toBe('#3b82f6')
    expect(standingsZoneColor('Champions League qualifying', '#b5e7ce')).toBe('#60a5fa')
    expect(standingsZoneColor('Şampiyonlar Ligi', '#81d6ac')).toBe('#3b82f6')
    expect(standingsZoneColor('Şampiyonlar Ligi elemeleri', '#b5e7ce')).toBe('#60a5fa')

    expect(standingsZoneColor('Europa League', '#b2bfd0')).toBe('#f97316')
    expect(standingsZoneColor('Europa League qualifying', '#b2bfd0')).toBe('#fb923c')
    expect(standingsZoneColor('Avrupa Ligi', '#b2bfd0')).toBe('#f97316')
    expect(standingsZoneColor('Avrupa Ligi elemeleri', '#b2bfd0')).toBe('#fb923c')

    expect(standingsZoneColor('Conference League qualifying', '#c6d1e0')).toBe('#22c55e')
    expect(standingsZoneColor('Konferans Ligi elemeleri', '#c6d1e0')).toBe('#22c55e')
  })

  it('preserves fallback color for non-European zones and null notes', () => {
    expect(standingsZoneColor('Relegation', '#ff7f84')).toBe('#ff7f84')
    expect(standingsZoneColor('Küme düşme', '#ff7f84')).toBe('#ff7f84')
    expect(standingsZoneColor(null, null)).toBeNull()
  })
})
