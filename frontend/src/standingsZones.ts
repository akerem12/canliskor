/**
 * Maps European qualification labels (English or Turkish) to consistent broadcast colors:
 * Champions League = blue, Europa League = orange, Conference League = green.
 * Non-European zones keep the backend-provided color.
 */
export function standingsZoneColor(note: string | null, fallbackColor: string | null): string | null {
  if (!note) return fallbackColor
  const lower = note.toLowerCase()
  const isQualifying = lower.includes('qualifying')
    || lower.includes('playoff')
    || lower.includes('play-off')
    || lower.includes('elemeleri')

  if (lower.includes('champions league') || lower.includes('şampiyonlar ligi')) {
    return isQualifying ? '#60a5fa' : '#3b82f6'
  }
  if (lower.includes('europa league') || lower.includes('avrupa ligi')) {
    return isQualifying ? '#fb923c' : '#f97316'
  }
  if (lower.includes('conference league') || lower.includes('konferans ligi')) {
    return '#22c55e'
  }
  return fallbackColor
}
