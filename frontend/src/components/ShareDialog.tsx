import { useEffect, useId, useMemo, useRef, useState } from 'react'
import { apiUrl } from '../api/base'
import type { Match, MatchEvent } from '../api/types'
import { useI18n } from '../i18n/useI18n'
import { isNativeApp } from '../native/app'
import { drawShareCard, shareCardOf, ShareCardSize } from '../shareCard'
import { CloseIcon, ShareIcon } from './Icons'

const linkTo = (match: Match) => new URL(`${apiUrl('/')}?${new URLSearchParams({ league: match.leagueCode, match: match.id })}`, window.location.href)

/** What the browser offers here. The app's web view can neither share nor save a file. */
function abilities(file: File | null) {
  const canShare = !isNativeApp && typeof navigator.share === 'function'
  return { canShare, canShareFile: canShare && file !== null && navigator.canShare?.({ files: [file] }) === true, canSave: !isNativeApp && file !== null }
}

/** A picture of the match, to send or to save, and the link to its page. */
export function ShareDialog({ match, leagueName, events, isHidden, onClose }: {
  match: Match
  leagueName: string
  events: MatchEvent[]
  isHidden: boolean
  onClose: () => void
}) {
  const { t } = useI18n()
  const titleId = useId()
  const dialogRef = useRef<HTMLDialogElement>(null)
  const canvasRef = useRef<HTMLCanvasElement>(null)
  const [file, setFile] = useState<File | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const link = linkTo(match)
  // As it was when the window was opened: a picture that changes under the finger is no use.
  const [card] = useState(() => shareCardOf(match, leagueName, events, isHidden, link.host, t))
  const names = useMemo(() => `${card.home} - ${card.away}`, [card])

  useEffect(() => {
    const dialog = dialogRef.current
    if (dialog && !dialog.open) dialog.showModal()
  }, [])

  useEffect(() => {
    const canvas = canvasRef.current
    if (!canvas) return
    let isGone = false
    // Made now rather than when it is asked for: Safari only shares straight from the click.
    const draw = () => {
      if (isGone) return
      drawShareCard(canvas, card)
      canvas.toBlob(blob => {
        if (!isGone && blob) setFile(new File([blob], 'canliskor.png', { type: 'image/png' }))
      }, 'image/png')
    }
    Promise.all([500, 700, 800].map(weight => document.fonts.load(`${weight} 40px Inter`, names))).then(draw, draw)
    return () => { isGone = true }
  }, [card, names])

  const { canShare, canShareFile, canSave } = abilities(file)
  const share = async () => {
    try {
      await navigator.share(canShareFile && file ? { files: [file], title: names, text: `${names} ${link}` } : { title: names, url: link.href })
    } catch (error) {
      // Closed without choosing anybody: that is no failure.
      if (!(error instanceof DOMException && error.name === 'AbortError')) setMessage(`${t.share.failed} ${link}`)
    }
  }
  const save = () => {
    if (!file) return
    const address = URL.createObjectURL(file)
    const anchor = document.createElement('a')
    anchor.href = address
    anchor.download = file.name
    anchor.click()
    setTimeout(() => URL.revokeObjectURL(address), 10_000)
    setMessage(t.share.saved)
  }
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(link.href)
      setMessage(t.share.copied)
    } catch {
      setMessage(`${t.share.failed} ${link}`)
    }
  }

  return (
    <dialog
      ref={dialogRef}
      className="sheet share"
      aria-labelledby={titleId}
      onClose={onClose}
      onPointerDown={event => {
        if (event.target === event.currentTarget) dialogRef.current?.close()
      }}
    >
      <div className="sheet__body">
        <header className="sheet__top">
          <div className="sheet__who"><h2 id={titleId}>{t.share.title}</h2></div>
          <button className="sheet__close" aria-label={t.common.close} title={t.common.close} onClick={() => dialogRef.current?.close()}><CloseIcon size={16} /></button>
        </header>
        {!isNativeApp && (
          <canvas ref={canvasRef} className="share__picture" width={ShareCardSize} height={ShareCardSize} role="img" aria-label={t.share.card(card.home, card.middle, card.away)} />
        )}
        <div className="share__buttons">
          {canShare && <button className="button button--primary" onClick={() => void share()}><ShareIcon size={16} /> {t.matchActions.share}</button>}
          {!isNativeApp && <button className="button" disabled={!canSave} onClick={save}>{t.share.download}</button>}
          <button className={canShare ? 'button' : 'button button--primary'} onClick={() => void copy()}>{t.share.copy}</button>
        </div>
        <p className="share__message" role="status">{message}</p>
      </div>
    </dialog>
  )
}
