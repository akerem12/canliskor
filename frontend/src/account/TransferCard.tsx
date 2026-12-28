import { useI18n } from '../i18n/useI18n'
import { useProblemText } from './useSubmit'
import { useTransfer } from './useTransfer'

/**
 * Asks whether what was kept on this device without an account shall go into the account, and says how it went.
 * @param always On the account page it is offered also after "no" or "later"; elsewhere only what is new is asked about.
 */
export function TransferCard({ always = false }: { always?: boolean }) {
  const { t } = useI18n()
  const problemText = useProblemText()
  const { found, asking, running, unfinished, problem, outcome, start, later, decline, close } = useTransfer()
  const words = t.account.transfer
  const reasons: Record<string, string> = words.reasons

  const card = (content: React.ReactNode) => (
    <section className="panel" aria-labelledby="account-transfer" aria-busy={running}>
      <h3 className="panel__title" id="account-transfer">{words.title}</h3>
      {content}
    </section>
  )

  if (running) return card(<p className="account-text" role="status">{words.running}</p>)

  if (outcome) {
    const added = words.list(outcome.added.teams, outcome.added.leagues, outcome.added.matches, outcome.added.players)
    return card(
      <>
        <p className="account-text" role="status">{added ? words.done(added) : words.nothingNew}</p>
        {outcome.left.length > 0 && (
          <>
            <p className="account-text">{words.left}</p>
            <ul className="account-list">
              {outcome.left.map(({ name, reason }, i) => <li key={i}>{name || words.oneMatch}: {reasons[reason] ?? words.reasons.unreadable}</li>)}
            </ul>
          </>
        )}
        {outcome.damaged > 0 && <p className="account-text">{words.damaged(outcome.damaged)}</p>}
        {outcome.over > 0 && <p className="account-text">{words.over(outcome.over)}</p>}
        <div className="entry__actions"><button className="button" onClick={close}>{words.close}</button></div>
      </>,
    )
  }

  if (unfinished || problem) {
    return card(
      <>
        {problem && <p className="entry__failure" role="alert">{problemText(problem)}</p>}
        <p className="account-text">{unfinished ? words.unfinished : words.failed}</p>
        <div className="entry__actions">
          <button className="button" onClick={start}>{t.common.tryAgain}</button>
          {!unfinished && <button className="button" onClick={close}>{words.close}</button>}
        </div>
      </>,
    )
  }

  if (!found || !(asking || always)) return null
  const list = words.list(found.teams.length, found.leagues.length, found.matches.length, found.players.length)
  return card(
    <>
      <p className="account-text"><strong>{asking ? words.question(list) : words.stillHere(list)}</strong></p>
      <p className="account-text">{words.explain}</p>
      <div className="entry__actions">
        <button className="button button--primary" onClick={start}>{words.accept}</button>
        {asking && <button className="button" onClick={later}>{words.later}</button>}
        {asking && <button className="button" onClick={decline}>{words.decline}</button>}
      </div>
    </>,
  )
}
