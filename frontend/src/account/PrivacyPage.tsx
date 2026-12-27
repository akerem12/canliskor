import { useEffect } from 'react'
import { useI18n } from '../i18n/useI18n'
import { privacyText } from './privacyText'
import { useAuth } from './useAuth'

export function PrivacyPage({ onBack }: { onBack: () => void }) {
  const { t, language } = useI18n()
  const { contactEmail } = useAuth()
  const text = privacyText[language]

  useEffect(() => {
    document.title = `${text.title} · CanlıSkor`
  }, [text.title])

  return (
    <main id="main-content">
      <button className="page__back" onClick={onBack}>{t.common.back}</button>
      <h2 className="page__title page__title--below">{text.title}</h2>
      <article className="panel prose">
        <p>{text.intro}</p>
        <p>{contactEmail ? text.contact(contactEmail) : text.noContact}</p>
        {text.sections.map(section => (
          <section key={section.title}>
            <h3>{section.title}</h3>
            {section.body.map(part => (typeof part === 'string'
              ? <p key={part}>{part}</p>
              : <ul key={part[0]}>{part.map(point => <li key={point}>{point}</li>)}</ul>))}
          </section>
        ))}
        <p className="account-card__small">{text.updated}</p>
      </article>
    </main>
  )
}
