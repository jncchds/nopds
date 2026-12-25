import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { readerCommand, type ReaderCommand } from '../lib/readerKeys'

export type SideTab = 'contents' | 'marks' | 'search'
export type Panel = SideTab | 'appearance'

export interface ReaderPanels {
  open: Panel | null
  show: (panel: Panel) => void
  toggle: (panel: Panel) => void
  close: () => void
}

/** Which panel of the reader is open. The focus returns to where it was, or to the book. */
export function useReaderPanels(focusBook: () => void): ReaderPanels {
  const [open, setOpen] = useState<Panel | null>(null)
  const from = useRef<HTMLElement | null>(null)
  const latest = useRef({ open, focusBook })
  useEffect(() => { latest.current = { open, focusBook } })

  const show = useCallback((panel: Panel) => {
    if (!latest.current.open) from.current = document.activeElement as HTMLElement | null
    setOpen(panel)
  }, [])

  const close = useCallback(() => {
    if (!latest.current.open) return
    setOpen(null)
    const back = from.current
    // From inside the book, the active element is only the frame's host.
    if (back?.isConnected && back.matches('button')) back.focus()
    else latest.current.focusBook()
  }, [])

  const toggle = useCallback((panel: Panel) => (latest.current.open === panel ? close() : show(panel)), [show, close])

  return useMemo(() => ({ open, show, toggle, close }), [open, show, toggle, close])
}

interface Actions {
  panels: ReaderPanels
  search: { state: unknown; step: (by: 1 | -1) => boolean; clear: () => void }
  onBookmark?: () => void
  /** False when the format has no text to mark. */
  hasContents: boolean
  hasMarks: boolean
  hasSearch: boolean
  /** Closes the menu of a selection; false when there is none. */
  closeMenu?: () => boolean
}

/** Handles the reader's shortcuts, except turning pages. True when the key meant something. */
export function useReaderCommands(actions: Actions): (e: KeyboardEvent) => boolean {
  const latest = useRef(actions)
  useEffect(() => { latest.current = actions })
  return useCallback((e: KeyboardEvent) => {
    const command = readerCommand(e)
    if (!command || !run(command, latest.current)) return false
    e.preventDefault()
    return true
  }, [])
}

function run(command: ReaderCommand, { panels, search, onBookmark, hasContents, hasMarks, hasSearch, closeMenu }: Actions): boolean {
  switch (command) {
    case 'next': return search.step(1)
    case 'previous': return search.step(-1)
    case 'bookmark':
      onBookmark?.()
      return !!onBookmark
    case 'selection': {
      const first = document.querySelector<HTMLElement>('[data-selection-menu] button')
      first?.focus()
      return !!first
    }
    case 'close':
      if (closeMenu?.()) return true
      if (panels.open) panels.close()
      else if (search.state) search.clear()
      else return false
      return true
    case 'search': {
      if (!hasSearch) return false
      panels.show('search')
      // Already open: back to the field.
      document.querySelector<HTMLInputElement>('[data-search-field]')?.select()
      return true
    }
    case 'marks':
      if (hasMarks) panels.toggle('marks')
      return hasMarks
    case 'contents':
      if (hasContents) panels.toggle('contents')
      return hasContents
    default:
      panels.toggle(command)
      return true
  }
}
