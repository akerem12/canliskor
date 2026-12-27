import { UserIcon } from '../components/Icons'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { userOf } from './authState'
import { useAuth } from './useAuth'

/** In the header: the way to one's account, or to signing in. Not there on a server without accounts. */
export function AccountButton({ active, onNavigate }: { active: boolean; onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const { state, available } = useAuth()
  if (!available) return null

  const user = userOf(state)
  // Until it is known, neither is claimed.
  const label = user ? t.account.open : state.status === 'guest' ? t.account.signIn : t.account.title
  return (
    <button
      className={`tools__button account-button${user ? ' account-button--on' : ''}`}
      aria-label={label}
      aria-current={active ? 'page' : undefined}
      title={label}
      onClick={() => onNavigate({ view: 'account' })}
    >
      <UserIcon size={16} />
      <span className="account-button__label">{label}</span>
    </button>
  )
}
