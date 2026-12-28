// The steps of a transfer. What was agreed to is written down before it is sent. If the answer gets lost, the page is
// closed or a second tab does the same, the very same transfer is sent again, which the server counts once.
// Nothing leaves this device before the server has said that it is in the account.

import { AlertsStorageKey } from '../alerts/alerts'
import { readDevice, writeDevice } from '../deviceStorage'
import { StorageKey as FavoritesStorageKey } from '../favorites/favorites'
import { LanguageStorageKey } from '../i18n/language'
import { OddsStorageKey } from '../oddsPreference'
import { randomId } from '../randomId'
import { ThemeStorageKey } from '../theme/theme'
import { AccountError, sendTransfer } from './api'
import type { DeviceTexts, Found, TransferNotes } from './transfer'
import { entriesOf, findOnDevice, isAnswer, isAnything, notesText, parseNotes, payloadOf, TransferStorageKey, withoutTransferred } from './transfer'

export interface TransferOutcome {
  added: { teams: number; leagues: number; matches: number; players: number }
  /** What the account didn't take, by name, and why as a code. All of it is still on this device. */
  left: { name: string; reason: string }[]
  damaged: number
  over: number
}

const readTexts = (): DeviceTexts => ({
  favorites: readDevice(FavoritesStorageKey),
  alerts: readDevice(AlertsStorageKey),
  language: readDevice(LanguageStorageKey),
  theme: readDevice(ThemeStorageKey),
  odds: readDevice(OddsStorageKey),
})

/** What a guest kept on this device, as of now. */
export const findNow = () => findOnDevice(readTexts(), Date.now())

const readNotes = () => parseNotes(readDevice(TransferStorageKey))

function changeNotes(change: (notes: TransferNotes) => void) {
  const notes = readNotes()
  change(notes)
  writeDevice(TransferStorageKey, notesText(notes))
}

/** Asked about, and not wanted (now). It stays on the device and can still be carried over from the account page. */
export const declineTransfer = (owner: string) =>
  changeNotes(notes => {
    notes.answered[owner] = entriesOf(findNow())
  })

/** The same request would be refused the same way: no use in keeping it. */
const isFinal = ({ status }: AccountError) => status >= 400 && status < 500 && ![401, 403, 408, 429].includes(status)

/** Empty for a match: only its number is known. */
function nameOf(found: Found, kind: string, id: string): string {
  if (kind === 'team') return found.teams.find(team => team.teamId === id)?.name ?? id
  if (kind === 'league') return found.leagues.find(league => league.code === id)?.name ?? id
  if (kind === 'player') return found.players.find(player => player.playerId === id)?.name ?? id
  return ''
}

/**
 * @returns Null if there was nothing (any more) to carry over: another tab was faster.
 * @throws AccountError if it isn't known to have arrived. Everything is still on this device then.
 */
export async function carryOver(owner: string): Promise<TransferOutcome | null> {
  const found = findNow()
  let agreed = readNotes().agreed[owner]
  if (!agreed) {
    if (!isAnything(found)) return null
    agreed = { importId: randomId(), payload: payloadOf(found) }
    const made = agreed
    changeNotes(notes => {
      notes.agreed[owner] = made
    })
  }

  let answer: unknown
  try {
    answer = await sendTransfer(agreed.importId, agreed.payload)
  } catch (error) {
    if (error instanceof AccountError && isFinal(error)) changeNotes(notes => delete notes.agreed[owner])
    throw error
  }
  if (!isAnswer(answer)) throw new AccountError('unexpected')

  // Read again: something may have been added or changed in another tab meanwhile.
  const texts = readTexts()
  const taken = typeof answer.added.players === 'number' ? agreed.payload : { ...agreed.payload, players: [] }
  const rest = withoutTransferred(texts, taken, answer.rejected)
  if (rest.favorites !== texts.favorites) writeDevice(FavoritesStorageKey, rest.favorites)
  if (rest.alerts !== texts.alerts) writeDevice(AlertsStorageKey, rest.alerts)

  // What couldn't be taken is in the report; it isn't asked about at every visit.
  const refused = answer.rejected.map(entry => `${entry.kind}:${entry.id}`)
  changeNotes(notes => {
    delete notes.agreed[owner]
    const left = entriesOf(findNow()).filter(entry => refused.includes(entry))
    if (left.length > 0) notes.answered[owner] = left
    else delete notes.answered[owner]
  })
  return {
    added: { ...answer.added, players: answer.added.players ?? 0 },
    left: answer.rejected.map(({ kind, id, reason }) => ({ name: nameOf(found, kind, id), reason })),
    damaged: found.damaged,
    over: found.over,
  }
}

/** One tab at a time. Without locks the server still counts the same transfer once. */
export const carryOverAlone = (owner: string): Promise<TransferOutcome | null> =>
  ('locks' in navigator ? navigator.locks.request('canliskor.import', () => carryOver(owner)) : carryOver(owner))
