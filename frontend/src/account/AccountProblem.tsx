import { useI18n } from '../i18n/useI18n'
import { useAccountData } from './useAccountData'
import { useProblemText } from './useSubmit'

/** A change that couldn't be saved has been undone on the page; here is why. Shown over whichever page is open. */
export function AccountProblem() {
  const { t } = useI18n()
  const { problem, dismissProblem } = useAccountData()
  const text = useProblemText()
  if (problem === null) return null

  return (
    <div className="toast" role="alert">
      <span>{t.account.notSaved} {text(problem)}</span>
      <button className="textlink" onClick={dismissProblem}>{t.account.transfer.close}</button>
    </div>
  )
}
