// The same rules as the server's (Core/Accounts), so a slip is noticed before anything is sent. The server's word
// counts.

export const MinPasswordLength = 10
export const MaxPasswordLength = 128

/** @returns The problem's code (account.problems in the dictionaries), or null. */
export function checkEmail(email: string): string | null {
  return /^[\x21-\x3f\x41-\x7e]{1,64}@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$/.test(email.trim()) && email.trim().length <= 254 ? null : 'invalid_email'
}

/** For a new password only; on signing in whatever was typed is sent. */
export function checkNewPassword(password: string, email?: string): string | null {
  if (password.length < MinPasswordLength) return 'password_too_short'
  if (password.length > MaxPasswordLength) return 'password_too_long'
  const lower = password.toLowerCase()
  const isAddress = email !== undefined && email !== '' && (lower === email.trim().toLowerCase() || lower === email.trim().toLowerCase().split('@')[0])
  // Counted as the server counts, in UTF-16 units.
  return isAddress || new Set(password.split('')).size < 5 ? 'password_too_simple' : null
}
