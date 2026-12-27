/**
 * Keeps the latest things for a while and never more than a fixed number of them, so that a page left open for days
 * doesn't grow. What is past its time is really thrown away, not just skipped.
 */
export class ExpiringCache<T> {
  private readonly entries = new Map<string, { value: T; expiresAt: number }>()
  private readonly max: number
  private readonly keepMs: number

  constructor(max: number, keepMs: number) {
    this.max = max
    this.keepMs = keepMs
  }

  get size() {
    return this.entries.size
  }

  get(key: string): T | undefined {
    const entry = this.entries.get(key)
    if (!entry) return undefined
    if (Date.now() < entry.expiresAt) return entry.value
    this.entries.delete(key)
    return undefined
  }

  set(key: string, value: T) {
    const now = Date.now()
    // Taken out first: a map keeps the order of the first time, and the oldest is what has to go.
    this.entries.delete(key)
    for (const [other, { expiresAt }] of this.entries) {
      if (expiresAt > now && this.entries.size < this.max) break
      this.entries.delete(other)
    }
    this.entries.set(key, { value, expiresAt: now + this.keepMs })
  }

  delete(key: string) {
    this.entries.delete(key)
  }

  clear() {
    this.entries.clear()
  }
}
