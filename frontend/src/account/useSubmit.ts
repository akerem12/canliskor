import type { FormEvent } from 'react'
import { useRef, useState } from 'react'
import { useI18n } from '../i18n/useI18n'
import { AccountError } from './api'

/** The words for a problem's code. */
export function useProblemText() {
  const { t } = useI18n()
  const words: Record<string, string> = t.account.problems
  return (code: string) => words[code] ?? t.account.problems.unexpected
}

/**
 * What every form here has in common: checks first and goes to the first wrong field, then one request at a time, and
 * whatever goes wrong said next to the button.
 */
export function useSubmit<Name extends string>(check: () => Partial<Record<Name, string | null>>, act: () => Promise<void>) {
  const text = useProblemText()
  const [problems, setProblems] = useState<Partial<Record<Name, string | null>>>({})
  const [failure, setFailure] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const running = useRef(false)

  const onSubmit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (running.current) return
    const form = event.currentTarget
    const found = check()
    setProblems(found)
    setFailure(null)
    if (Object.values(found).some(Boolean)) {
      requestAnimationFrame(() => form.querySelector<HTMLInputElement>('[aria-invalid]')?.focus())
      return
    }

    running.current = true
    setBusy(true)
    try {
      await act()
    } catch (error) {
      setFailure(error instanceof AccountError ? error.code : 'unexpected')
    } finally {
      running.current = false
      setBusy(false)
    }
  }

  return {
    onSubmit: (event: FormEvent<HTMLFormElement>) => void onSubmit(event),
    busy,
    failure,
    problem: (name: Name) => {
      const code = problems[name]
      return code ? text(code) : null
    },
  }
}
