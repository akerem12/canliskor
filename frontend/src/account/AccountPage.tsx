import { useEffect, useState } from 'react'
import { Skeleton } from '../components/common'
import { useI18n } from '../i18n/useI18n'
import type { AccountPageName, Route } from '../route'
import { AccountHome } from './AccountHome'
import { userOf } from './authState'
import { ForgotForm, LoginForm, RegisterForm, ResetForm, VerifyForm } from './GuestForms'
import { useAuth } from './useAuth'

interface Props {
  page?: AccountPageName
  onNavigate: (route: Route) => void
  onBack: () => void
}

/** One's own account; for a guest the ways into one. */
export function AccountPage({ page, onNavigate, onBack }: Props) {
  const { t } = useI18n()
  const { state, available, check } = useAuth()
  const [deleted, setDeleted] = useState(false)
  const user = userOf(state)

  useEffect(() => {
    document.title = `${t.account.title} · CanlıSkor`
  }, [t.account.title])

  // A mailed link works whoever is signed in here, so those two pages don't wait for the answer.
  const isLinkPage = page === 'verify' || page === 'reset'

  return (
    <main id="main-content">
      <button className="page__back" onClick={onBack}>{t.common.back}</button>
      <h2 className="page__title page__title--below">{t.account.title}</h2>
      {!available
        ? <p className="notice">{t.account.unavailable}</p>
        : isLinkPage
          ? page === 'verify' ? <VerifyForm onNavigate={onNavigate} /> : <ResetForm onNavigate={onNavigate} />
          : user
            // Another person's account starts from nothing: no list, no typed password of the one before.
            ? <AccountHome key={user.key} user={user} onNavigate={onNavigate} onDeleted={() => setDeleted(true)} />
            : state.status === 'initializing'
              ? (
                <section className="panel account-card" aria-busy>
                  {state.failed
                    ? (
                      <p role="alert">
                        {t.account.cantCheck}{' '}
                        <button className="textlink" onClick={check}>{t.common.tryAgain}</button>
                      </p>
                    )
                    : <p role="status">{t.account.checking}</p>}
                  <Skeleton rows={3} height={34} />
                </section>
              )
              : page === 'register' ? <RegisterForm onNavigate={onNavigate} />
              : page === 'forgot' ? <ForgotForm onNavigate={onNavigate} />
              : (
                <LoginForm
                  onNavigate={onNavigate}
                  notice={deleted ? t.account.remove.done : state.status === 'guest' && state.notice ? t.account.sessionEnded : null}
                />
              )}
    </main>
  )
}
