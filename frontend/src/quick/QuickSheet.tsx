import { useEffect, useId, useRef } from 'react'
import { CloseIcon } from '../components/Icons'
import { Notice } from '../components/Notice'
import { useI18n } from '../i18n/useI18n'
import { QuickMatchPanel } from './QuickMatchPanel'
import type { QuickMatchProps } from './QuickMatch'

/**
 * The match over the list, where there is no room beside it. It is a modal dialog of the browser's: the page behind it
 * neither scrolls nor takes the focus, and Esc, Back on Android and a tap outside close it.
 */
export function QuickSheet({ onClose, ...match }: QuickMatchProps & { onClose: () => void }) {
  const { t } = useI18n()
  const titleId = useId()
  const dialogRef = useRef<HTMLDialogElement>(null)
  const pressedOutside = useRef(false)
  const { matchId } = match.selected

  useEffect(() => {
    const dialog = dialogRef.current
    if (dialog && !dialog.open) dialog.showModal()
    return () => {
      // Closed by Back or by the window growing: the browser gives the focus back only if the dialog closes itself.
      dialog?.close()
      if (document.activeElement === document.body) {
        document.querySelector<HTMLElement>(`[data-match="${CSS.escape(matchId)}"]`)?.focus({ preventScroll: true })
      }
    }
  }, [matchId])

  return (
    <dialog
      ref={dialogRef}
      className="matchsheet"
      aria-labelledby={titleId}
      onCancel={event => {
        event.preventDefault()
        onClose()
      }}
      onPointerDown={event => { pressedOutside.current = event.target === event.currentTarget }}
      onClick={event => {
        if (pressedOutside.current && event.target === event.currentTarget) onClose()
        pressedOutside.current = false
      }}
    >
      <header className="matchsheet__head">
        <h2 id={titleId}>{t.quick.title}</h2>
        <button className="iconbutton" aria-label={t.common.close} title={t.common.close} onClick={onClose}><CloseIcon size={20} /></button>
      </header>
      <div className="matchsheet__body"><QuickMatchPanel {...match} /></div>
      <Notice />
    </dialog>
  )
}
