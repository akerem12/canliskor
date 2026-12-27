import { useCallback, useRef, useState } from 'react'
import type { ComponentType, ReactNode } from 'react'
import { reloadForNewVersion } from '../newVersion'
import { loadPlayerDialog } from './loadPlayerDialog'
import type { PlayerRef } from './usePlayerProfile'
import { PlayerProfileContext } from './usePlayerProfile'

interface Opened {
  player: PlayerRef
  Dialog: ComponentType<{ player: PlayerRef; onClose: () => void }>
}

/** Lets any player's name on any page open that player's profile, shown as a dialog over the page. */
export function PlayerProfileProvider({ children }: { children: ReactNode }) {
  const [opened, setOpened] = useState<Opened | null>(null)
  const returnFocusRef = useRef<HTMLElement | null>(null)
  const open = useCallback((player: PlayerRef) => {
    const active = document.activeElement
    returnFocusRef.current = active instanceof HTMLElement && !active.closest('dialog') ? active : null
    loadPlayerDialog().then(Dialog => setOpened({ player, Dialog }), () => void reloadForNewVersion())
  }, [])
  const close = useCallback(() => {
    setOpened(null)
    const target = returnFocusRef.current
    returnFocusRef.current = null
    if (target?.isConnected) target.focus()
  }, [])

  return (
    <PlayerProfileContext.Provider value={open}>
      {children}
      {opened && <opened.Dialog key={opened.player.playerId} player={opened.player} onClose={close} />}
    </PlayerProfileContext.Provider>
  )
}
