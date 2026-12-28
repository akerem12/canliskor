import type { Match, MatchDetail } from '../api/types'
import { useI18n } from '../i18n/useI18n'
import { matchSummary } from '../matchSummary'

/** The match in a few sentences. Nothing before kickoff. */
export function MatchSummary({ match, detail }: { match: Match; detail: MatchDetail }) {
  const { t } = useI18n()
  // The pushed match has the live clock, but its score can be a moment ahead of the events: then the detail's own.
  const isInStep = match.score?.home === detail.match.score?.home && match.score?.away === detail.match.score?.away
  const sentences = matchSummary(isInStep ? match : detail.match, detail.events, detail.stats, t)
  if (sentences.length === 0) return null

  return (
    <section className="overview__card" aria-label={t.summary.title}>
      <header className="overview__head"><h3>{t.summary.title}</h3></header>
      <p className="summary">{sentences.join(' ')}</p>
      <p className="overview__note">{t.summary.note}</p>
    </section>
  )
}
