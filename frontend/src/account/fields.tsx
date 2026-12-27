import type { FormEvent, ReactNode } from 'react'
import { useId, useState } from 'react'
import { useI18n } from '../i18n/useI18n'
import { useProblemText } from './useSubmit'

interface FieldProps {
  label: string
  type?: 'email' | 'password'
  value: string
  onChange: (value: string) => void
  /** Tells a password manager what belongs here. */
  autoComplete: 'username' | 'current-password' | 'new-password'
  hint?: string
  /** In words; also marks the field as wrong for screen readers. */
  problem?: string | null
}

export function Field({ label, type = 'password', value, onChange, autoComplete, hint, problem }: FieldProps) {
  const { t } = useI18n()
  const id = useId()
  const [visible, setVisible] = useState(false)
  const described = [hint && `${id}-hint`, problem && `${id}-problem`].filter(Boolean).join(' ')
  const eye = visible ? t.account.hidePassword : t.account.showPassword

  return (
    <div className="field">
      <label className="field__label" htmlFor={id}>{label}</label>
      <div className="field__box">
        <input
          id={id}
          className="field__input"
          type={type === 'password' && visible ? 'text' : type}
          value={value}
          onChange={e => onChange(e.target.value)}
          autoComplete={autoComplete}
          autoCapitalize="none"
          autoCorrect="off"
          spellCheck={false}
          aria-invalid={problem ? true : undefined}
          aria-describedby={described || undefined}
        />
        {type === 'password' && (
          <button type="button" className="field__eye" aria-label={eye} title={eye} aria-pressed={visible} onClick={() => setVisible(v => !v)}>
            <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.75" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
              <path d="M2.5 12S6 5.5 12 5.5 21.5 12 21.5 12 18 18.5 12 18.5 2.5 12 2.5 12Z" />
              <circle cx="12" cy="12" r="2.8" />
              {!visible && <path d="M4 20 20 4" />}
            </svg>
          </button>
        )}
      </div>
      {hint && <p className="field__hint" id={`${id}-hint`}>{hint}</p>}
      {problem && <p className="field__problem" id={`${id}-problem`}>{problem}</p>}
    </div>
  )
}

interface FormProps {
  form: { onSubmit: (event: FormEvent<HTMLFormElement>) => void; busy: boolean; failure: string | null }
  submit: string
  danger?: boolean
  children: ReactNode
  /** Next to the button. */
  extra?: ReactNode
}

export function Form({ form, submit, danger = false, children, extra }: FormProps) {
  const { t } = useI18n()
  const text = useProblemText()

  return (
    // The browser's own bubbles are in its language, not the site's.
    <form className="entry" noValidate onSubmit={form.onSubmit} aria-busy={form.busy}>
      {children}
      {form.failure && <p className="entry__failure" role="alert">{text(form.failure)}</p>}
      <div className="entry__actions">
        <button type="submit" className={danger ? 'button button--danger' : 'button button--primary'} disabled={form.busy}>
          {form.busy ? t.account.working : submit}
        </button>
        {extra}
      </div>
    </form>
  )
}

export function RememberBox({ checked, onChange }: { checked: boolean; onChange: (checked: boolean) => void }) {
  const { t } = useI18n()
  return (
    <label className="check">
      <input type="checkbox" checked={checked} onChange={e => onChange(e.target.checked)} />
      {t.account.remember}
    </label>
  )
}
