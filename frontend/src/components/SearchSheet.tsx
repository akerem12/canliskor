import { useEffect, useId, useRef } from 'react'
import { useI18n } from '../i18n/useI18n'
import type { Route } from '../route'
import { CloseIcon } from './Icons'
import { SearchBox } from './SearchBox'

/** The search in a window of its own, where the header has no room for its field. */
export function SearchSheet({ onNavigate, onClose }: { onNavigate: (route: Route) => void; onClose: () => void }) {
  const { t } = useI18n()
  const titleId = useId()
  const dialogRef = useRef<HTMLDialogElement>(null)

  useEffect(() => {
    const dialog = dialogRef.current
    if (!dialog || dialog.open) return
    dialog.showModal()
    dialog.querySelector('input')?.focus()
  }, [])

  return (
    <dialog
      ref={dialogRef}
      className="searchsheet"
      aria-labelledby={titleId}
      onClose={onClose}
      onPointerDown={event => {
        if (event.target === event.currentTarget) dialogRef.current?.close()
      }}
    >
      <header className="searchsheet__head">
        <h2 id={titleId}>{t.search.open}</h2>
        <button className="iconbutton" aria-label={t.common.close} title={t.common.close} onClick={() => dialogRef.current?.close()}><CloseIcon size={20} /></button>
      </header>
      <SearchBox
        variant="sheet"
        onNavigate={route => {
          dialogRef.current?.close()
          onNavigate(route)
        }}
      />
    </dialog>
  )
}
