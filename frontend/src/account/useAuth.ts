import { createContext, useContext } from 'react'
import type { User } from './api'
import type { AuthState } from './authState'

export interface Auth {
  state: AuthState
  /** False once it is known that this server has no accounts: then nothing about them is shown. */
  available: boolean
  /** False while the server can't send mails: nobody new, and no forgotten passwords. */
  canRegister: boolean
  /** Whom to write to about one's data. */
  contactEmail: string | null
  signedIn: (user: User) => void
  signedOut: () => void
  /** What was on this device is being carried over into the account, or no longer. */
  importing: (running: boolean) => void
  /** Asks the server again. */
  check: () => void
}

export const AuthContext = createContext<Auth | null>(null)

export function useAuth(): Auth {
  const value = useContext(AuthContext)
  if (!value) throw new Error('useAuth needs an AuthProvider above it')
  return value
}
