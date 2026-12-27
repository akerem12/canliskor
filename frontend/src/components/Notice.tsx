import { useI18n } from '../i18n/useI18n'
import { say, useNotice } from '../notice'
import { CloseIcon } from './Icons'

/** What the page has to say in passing, such as why a bell can't be switched on. */
export function Notice() {
  const { t } = useI18n()
  const text = useNotice()

  return (
    <div role="status">
      {text && (
        <div className="toast">
          <span>{text}</span>
          <button className="iconbutton iconbutton--small" aria-label={t.common.close} onClick={() => say(null)}><CloseIcon size={16} /></button>
        </div>
      )}
    </div>
  )
}
