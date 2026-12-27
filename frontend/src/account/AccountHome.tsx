import { useEffect, useState } from 'react'
import { useAlerts } from '../alerts/useAlerts'
import { PushProblemNotice, TeamAlertsNotice } from '../alerts/AlertControls'
import { Skeleton } from '../components/common'
import { useI18n } from '../i18n/useI18n'
import { isNativeApp } from '../native/app'
import type { Route } from '../route'
import { formatDate, formatTime } from '../time'
import type { AccountDevice, User } from './api'
import { AccountError, changePassword, deleteAccount, exportAccount, getDevices, removeDevice, signOut, signOutEverywhere } from './api'
import { Field, Form } from './fields'
import { TransferCard } from './TransferCard'
import { useAccountData } from './useAccountData'
import { useAuth } from './useAuth'
import { useProblemText, useSubmit } from './useSubmit'
import { checkNewPassword, MinPasswordLength } from './validation'

interface Props {
  user: User
  onNavigate: (route: Route) => void
  /** The account is gone: what to say afterwards, on the page a guest sees. */
  onDeleted: () => void
}

/** Runs something a button does, once at a time, and has its problem in words. */
function useAction() {
  const text = useProblemText()
  const [busy, setBusy] = useState<string | null>(null)
  const [problem, setProblem] = useState<string | null>(null)

  const run = async (name: string, action: () => Promise<void>) => {
    if (busy !== null) return
    setBusy(name)
    setProblem(null)
    try {
      await action()
    } catch (error) {
      setProblem(text(error instanceof AccountError ? error.code : 'unexpected'))
    } finally {
      setBusy(null)
    }
  }
  return { busy, problem, run: (name: string, action: () => Promise<void>) => void run(name, action) }
}

export function AccountHome({ user, onNavigate, onDeleted }: Props) {
  const { t } = useI18n()
  const { signedOut } = useAuth()
  const { saved } = useAccountData()
  const { busy, problem, run } = useAction()

  return (
    <>
      <section className="panel" aria-labelledby="account-who">
        <h3 className="panel__title" id="account-who">{t.account.home.signedInAs}</h3>
        <div className="account-row">
          <div className="account-row__text">
            <strong className="account-email">{user.email}</strong>
            <span className="account-row__small">{t.account.home.since(formatDate(user.createdAt, t))}</span>
          </div>
          <button
            className="button"
            disabled={busy !== null}
            onClick={() => run('out', async () => {
              // A star clicked a moment ago may still be on its way.
              await saved()
              await signOut()
              signedOut()
            })}
          >
            {t.account.home.signOut}
          </button>
        </div>
        {problem && <p className="entry__failure" role="alert">{problem}</p>}
        <p className="panel__note">{t.account.home.synced}</p>
      </section>

      <TransferCard always />

      <NotificationsPanel />
      <DevicesPanel />
      <PasswordPanel user={user} />
      <DataPanel onNavigate={onNavigate} />
      <DeletePanel user={user} onDeleted={onDeleted} />
    </>
  )
}

function NotificationsPanel() {
  const { t } = useI18n()
  const { permission } = useAlerts()

  return (
    <section className="panel" aria-labelledby="account-notifications">
      <h3 className="panel__title" id="account-notifications">{t.account.notifications.title}</h3>
      {permission === 'granted'
        ? (
          <>
            <p className="account-text">{t.account.notifications.granted}</p>
            <PushProblemNotice />
          </>
        )
        : (
          <>
            <p className="account-text">{t.account.notifications.ask}</p>
            {/* Says why not, or has the button to allow them. */}
            <TeamAlertsNotice teamCount={1} />
          </>
        )}
    </section>
  )
}

/** The devices that are signed in, and those that only still get the account's notifications. */
function DevicesPanel() {
  const { t } = useI18n()
  const { signedOut } = useAuth()
  const { saved } = useAccountData()
  const { busy, problem, run } = useAction()
  const [devices, setDevices] = useState<AccountDevice[] | null>(null)
  const [failed, setFailed] = useState(false)
  const [attempt, setAttempt] = useState(0)

  useEffect(() => {
    let gone = false
    getDevices().then(
      list => {
        if (!gone) setDevices(list)
      },
      () => {
        if (!gone) setFailed(true)
      },
    )
    return () => {
      gone = true
    }
  }, [attempt])

  return (
    <section className="panel" aria-labelledby="account-sessions">
      <h3 className="panel__title" id="account-sessions">{t.account.sessions.title}</h3>
      {failed && (
        <p className="entry__failure" role="alert">
          {t.account.sessions.failed}{' '}
          <button className="notice__retry" onClick={() => { setFailed(false); setAttempt(n => n + 1) }}>{t.common.tryAgain}</button>
        </p>
      )}
      {!devices && !failed && <Skeleton rows={2} height={34} />}
      {devices && (
        <ul className="session-list">
          {[...devices].sort((a, b) => Number(b.isCurrent) - Number(a.isCurrent) || b.lastSeenAt.localeCompare(a.lastSeenAt)).map(device => {
            const name = device.name ?? t.account.sessions.unknown
            const facts = [
              device.platform === 'android' ? t.account.sessions.app : t.account.sessions.web,
              t.account.sessions.lastSeen(`${formatDate(device.lastSeenAt, t)} ${formatTime(device.lastSeenAt)}`),
              device.sessions === 0 && t.account.sessions.noSession,
              device.hasNotifications && t.account.sessions.notified,
            ]
            return (
              <li key={device.id} className="account-row">
                <div className="account-row__text">
                  <strong>{name}</strong>
                  <span className="account-row__small">{facts.filter(Boolean).join(' · ')}</span>
                </div>
                {device.isCurrent
                  ? <span className="badge">{t.account.sessions.current}</span>
                  : (
                    <button
                      className="button button--small"
                      aria-label={t.account.sessions.endLabel(name)}
                      disabled={busy !== null}
                      onClick={() => run(device.id, async () => {
                        await removeDevice(device.id)
                        setDevices(list => list?.filter(d => d.id !== device.id) ?? null)
                      })}
                    >
                      {busy === device.id ? t.account.working : t.account.sessions.end}
                    </button>
                  )}
              </li>
            )
          })}
        </ul>
      )}
      {devices && devices.length > 1 && <p className="account-text">{t.account.sessions.endHint}</p>}
      {problem && <p className="entry__failure" role="alert">{problem}</p>}
      <div className="entry__actions">
        <button
          className="button"
          disabled={busy !== null}
          onClick={() => run('all', async () => {
            await saved()
            await signOutEverywhere()
            signedOut()
          })}
        >
          {t.account.sessions.endAll}
        </button>
        <span className="account-row__small">{t.account.sessions.endAllHint}</span>
      </div>
    </section>
  )
}

/** Tells a password manager whose password it is; nobody else sees it. */
const Whose = ({ user }: { user: User }) => <input type="text" autoComplete="username" value={user.email} readOnly hidden />

function PasswordPanel({ user: owner }: { user: User }) {
  const { t, language } = useI18n()
  const { signedIn } = useAuth()
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [done, setDone] = useState(false)
  const form = useSubmit(
    () => ({ current: current === '' ? 'password_missing' : null, next: checkNewPassword(next) }),
    async () => {
      setDone(false)
      const user = await changePassword(current, next, language)
      setCurrent('')
      setNext('')
      setDone(true)
      signedIn(user)
    },
  )

  return (
    <section className="panel" aria-labelledby="account-password">
      <h3 className="panel__title" id="account-password">{t.account.changePassword.title}</h3>
      <Form form={form} submit={t.account.changePassword.submit}>
        <Whose user={owner} />
        <Field label={t.account.currentPassword} autoComplete="current-password" value={current} onChange={setCurrent} problem={form.problem('current')} />
        <Field
          label={t.account.newPassword}
          autoComplete="new-password"
          value={next}
          onChange={setNext}
          hint={t.account.passwordHint(MinPasswordLength)}
          problem={form.problem('next')}
        />
      </Form>
      {done && <p className="account-card__notice" role="status">{t.account.changePassword.done}</p>}
    </section>
  )
}

function DataPanel({ onNavigate }: { onNavigate: (route: Route) => void }) {
  const { t } = useI18n()
  const { busy, problem, run } = useAction()
  const [text, setText] = useState<string | null>(null)
  const [copied, setCopied] = useState(false)

  const show = () => run('export', async () => {
    const data = await exportAccount()
    if (isNativeApp) {
      // The app's web view can't save a file; there the text can be copied.
      setText(data)
      return
    }
    const url = URL.createObjectURL(new Blob([data], { type: 'application/json' }))
    const link = document.createElement('a')
    link.href = url
    link.download = 'canliskor.json'
    link.click()
    setTimeout(() => URL.revokeObjectURL(url), 10_000)
  })

  return (
    <section className="panel" aria-labelledby="account-data">
      <h3 className="panel__title" id="account-data">{t.account.data.title}</h3>
      <p className="account-text">{t.account.data.intro}</p>
      {text !== null && <textarea className="account-export" readOnly rows={8} value={text} aria-label={t.account.data.title} />}
      {problem && <p className="entry__failure" role="alert">{problem}</p>}
      <div className="entry__actions">
        {text === null
          ? <button className="button" disabled={busy !== null} onClick={show}>{busy ? t.account.working : t.account.data.export}</button>
          : (
            <button className="button" onClick={() => void navigator.clipboard.writeText(text).then(() => setCopied(true), () => {})}>
              {copied ? t.account.data.copied : t.account.data.copy}
            </button>
          )}
        <button className="textlink" onClick={() => onNavigate({ view: 'privacy' })}>{t.account.data.privacy}</button>
      </div>
    </section>
  )
}

function DeletePanel({ user, onDeleted }: { user: User; onDeleted: () => void }) {
  const { t } = useI18n()
  const { signedOut } = useAuth()
  const [open, setOpen] = useState(false)
  const [password, setPassword] = useState('')
  const form = useSubmit(
    () => ({ password: password === '' ? 'password_missing' : null }),
    async () => {
      await deleteAccount(password)
      onDeleted()
      signedOut()
    },
  )

  return (
    <section className="panel panel--danger" aria-labelledby="account-delete">
      <h3 className="panel__title" id="account-delete">{t.account.remove.title}</h3>
      <p className="account-text">{t.account.remove.intro}</p>
      {open
        ? (
          <Form
            form={form}
            submit={t.account.remove.submit}
            danger
            extra={<button type="button" className="button" onClick={() => { setOpen(false); setPassword('') }}>{t.account.remove.cancel}</button>}
          >
            <p className="account-text"><strong>{t.account.remove.confirm}</strong></p>
            <Whose user={user} />
            <Field label={t.account.password} autoComplete="current-password" value={password} onChange={setPassword} problem={form.problem('password')} />
          </Form>
        )
        : <div className="entry__actions"><button className="button button--danger-quiet" onClick={() => setOpen(true)}>{t.account.remove.start}</button></div>}
    </section>
  )
}
