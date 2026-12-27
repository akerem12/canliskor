import { useState } from 'react'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { forgotPassword, register, resendVerification, resetPassword, signIn, verifyEmail } from './api'
import { Field, Form, RememberBox } from './fields'
import { forgetLinkToken, useLinkToken } from './linkToken'
import { rememberByDefault } from './remember'
import { useAuth } from './useAuth'
import { useProblemText, useSubmit } from './useSubmit'
import { checkEmail, checkNewPassword, MinPasswordLength } from './validation'

interface Props {
  onNavigate: (route: Route) => void
}

const missing = (password: string) => (password === '' ? 'password_missing' : null)

export function LoginForm({ onNavigate, notice }: Props & { notice?: string | null }) {
  const { t, language } = useI18n()
  const { signedIn, canRegister } = useAuth()
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [remember, setRemember] = useState(rememberByDefault)
  const [resent, setResent] = useState(false)
  const form = useSubmit(
    () => ({ email: checkEmail(email), password: missing(password) }),
    async () => {
      setResent(false)
      signedIn(await signIn(email.trim(), password, remember))
    },
  )

  return (
    <section className="panel account-card">
      <h3 className="account-card__title">{t.account.login.title}</h3>
      {notice && <p className="account-card__notice" role="status">{notice}</p>}
      {!canRegister && <p className="account-card__notice">{t.account.noMail}</p>}
      <Form form={form} submit={t.account.login.submit}>
        <Field label={t.account.email} type="email" autoComplete="username" value={email} onChange={setEmail} problem={form.problem('email')} />
        <Field label={t.account.password} autoComplete="current-password" value={password} onChange={setPassword} problem={form.problem('password')} />
        <RememberBox checked={remember} onChange={setRemember} />
      </Form>
      {form.failure === 'email_unverified' && (resent
        ? <p className="account-card__notice" role="status">{t.account.register.resent}</p>
        : <ResendButton email={email} language={language} onSent={() => setResent(true)} />)}
      {canRegister && (
        <>
          <p className="account-card__more">
            <button className="textlink" onClick={() => onNavigate({ view: 'account', page: 'forgot' })}>{t.account.login.forgot}</button>
          </p>
          <p className="account-card__more">
            {t.account.login.noAccount}{' '}
            <button className="textlink" onClick={() => onNavigate({ view: 'account', page: 'register' })}>{t.account.login.register}</button>
          </p>
        </>
      )}
      <p className="account-card__small">{t.account.optional}</p>
    </section>
  )
}

function ResendButton({ email, language, onSent }: { email: string; language: string; onSent: () => void }) {
  const { t } = useI18n()
  const form = useSubmit(() => ({}), async () => {
    await resendVerification(email.trim(), language)
    onSent()
  })
  return <Form form={form} submit={t.account.register.resend}>{null}</Form>
}

export function RegisterForm({ onNavigate }: Props) {
  const { t, language } = useI18n()
  const { canRegister } = useAuth()
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [sentTo, setSentTo] = useState<string | null>(null)
  const [resent, setResent] = useState(false)
  const form = useSubmit(
    () => ({ email: checkEmail(email), password: checkNewPassword(password, email) }),
    async () => {
      await register(email.trim(), password, language)
      setPassword('')
      setSentTo(email.trim())
    },
  )

  if (sentTo !== null) {
    return (
      <section className="panel account-card">
        <h3 className="account-card__title">{t.account.register.sentTitle}</h3>
        <p role="status">{t.account.register.sent(sentTo)}</p>
        <p className="account-card__small">{t.account.register.sentHint}</p>
        {resent
          ? <p className="account-card__notice" role="status">{t.account.register.resent}</p>
          : <ResendButton email={sentTo} language={language} onSent={() => setResent(true)} />}
        <p className="account-card__more">
          <button className="textlink" onClick={() => onNavigate({ view: 'account' })}>{t.account.forgot.back}</button>
        </p>
      </section>
    )
  }

  return (
    <section className="panel account-card">
      <h3 className="account-card__title">{t.account.register.title}</h3>
      {canRegister
        ? (
          <>
            <p>{t.account.register.intro}</p>
            <Form form={form} submit={t.account.register.submit}>
              <Field label={t.account.email} type="email" autoComplete="username" value={email} onChange={setEmail} problem={form.problem('email')} />
              <Field
                label={t.account.password}
                autoComplete="new-password"
                value={password}
                onChange={setPassword}
                hint={t.account.passwordHint(MinPasswordLength)}
                problem={form.problem('password')}
              />
            </Form>
            <p className="account-card__small">
              {t.account.register.privacy}{' '}
              <button className="textlink" onClick={() => onNavigate({ view: 'privacy' })}>{t.account.register.privacyLink}</button>
            </p>
          </>
        )
        : <p className="account-card__notice">{t.account.noMail}</p>}
      <p className="account-card__more">
        {t.account.register.haveAccount}{' '}
        <button className="textlink" onClick={() => onNavigate({ view: 'account' })}>{t.account.login.submit}</button>
      </p>
      <p className="account-card__small">{t.account.optional}</p>
    </section>
  )
}

export function ForgotForm({ onNavigate }: Props) {
  const { t, language } = useI18n()
  const [email, setEmail] = useState('')
  const [sentTo, setSentTo] = useState<string | null>(null)
  const form = useSubmit(
    () => ({ email: checkEmail(email) }),
    async () => {
      await forgotPassword(email.trim(), language)
      setSentTo(email.trim())
    },
  )

  return (
    <section className="panel account-card">
      <h3 className="account-card__title">{t.account.forgot.title}</h3>
      {sentTo !== null
        ? <p role="status">{t.account.forgot.sent(sentTo)}</p>
        : (
          <>
            <p>{t.account.forgot.intro}</p>
            <Form form={form} submit={t.account.forgot.submit}>
              <Field label={t.account.email} type="email" autoComplete="username" value={email} onChange={setEmail} problem={form.problem('email')} />
            </Form>
          </>
        )}
      <p className="account-card__more">
        <button className="textlink" onClick={() => onNavigate({ view: 'account' })}>{t.account.forgot.back}</button>
      </p>
    </section>
  )
}

export function ResetForm({ onNavigate }: Props) {
  const { t, language } = useI18n()
  const { signedOut } = useAuth()
  const token = useLinkToken()
  const [password, setPassword] = useState('')
  const [done, setDone] = useState(false)
  const form = useSubmit(
    () => ({ password: checkNewPassword(password) }),
    async () => {
      await resetPassword(token!, password, language)
      setPassword('')
      setDone(true)
      forgetLinkToken()
      // Every session of the account has ended, this browser's too if it had one.
      signedOut()
    },
  )

  // Another link opened in this tab afterwards gets its form.
  if (done && token === null) {
    return (
      <section className="panel account-card">
        <h3 className="account-card__title">{t.account.reset.title}</h3>
        <p role="status">{t.account.reset.done}</p>
        <button className="button button--primary" onClick={() => onNavigate({ view: 'account' })}>{t.account.login.submit}</button>
      </section>
    )
  }

  return (
    <section className="panel account-card">
      <h3 className="account-card__title">{t.account.reset.title}</h3>
      {token === null
        ? <MissingLink onNew={() => onNavigate({ view: 'account', page: 'forgot' })} />
        : (
          <>
            <Form form={form} submit={t.account.reset.submit}>
              <Field
                label={t.account.newPassword}
                autoComplete="new-password"
                value={password}
                onChange={setPassword}
                hint={t.account.passwordHint(MinPasswordLength)}
                problem={form.problem('password')}
              />
            </Form>
            {form.failure === 'link_invalid' && (
              <button className="textlink" onClick={() => onNavigate({ view: 'account', page: 'forgot' })}>{t.account.link.newLink}</button>
            )}
          </>
        )}
    </section>
  )
}

/** The address is confirmed by the link, and that it is the right person by the password: the link alone is no key. */
export function VerifyForm({ onNavigate }: Props) {
  const { t } = useI18n()
  const { signedIn } = useAuth()
  const token = useLinkToken()
  const [password, setPassword] = useState('')
  const [remember, setRemember] = useState(rememberByDefault)
  const form = useSubmit(
    () => ({ password: missing(password) }),
    async () => {
      const user = await verifyEmail(token!, password, remember)
      forgetLinkToken()
      signedIn(user)
      onNavigate({ view: 'account' })
    },
  )

  return (
    <section className="panel account-card">
      <h3 className="account-card__title">{t.account.verify.title}</h3>
      {token === null
        ? <MissingLink onNew={() => onNavigate({ view: 'account', page: 'register' })} />
        : (
          <>
            <p>{t.account.verify.intro}</p>
            <Form form={form} submit={t.account.verify.submit}>
              <Field label={t.account.password} autoComplete="current-password" value={password} onChange={setPassword} problem={form.problem('password')} />
              <RememberBox checked={remember} onChange={setRemember} />
            </Form>
            {form.failure === 'link_invalid' && (
              <button className="textlink" onClick={() => onNavigate({ view: 'account' })}>{t.account.login.submit}</button>
            )}
          </>
        )}
    </section>
  )
}

function MissingLink({ onNew }: { onNew: () => void }) {
  const { t } = useI18n()
  const text = useProblemText()
  const { canRegister } = useAuth()
  return (
    <>
      <p>{t.account.link.missing}</p>
      {canRegister
        ? <button className="button" onClick={onNew}>{t.account.link.newLink}</button>
        : <p className="account-card__notice">{text('mail_unavailable')}</p>}
    </>
  )
}
