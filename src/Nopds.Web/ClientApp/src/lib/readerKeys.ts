const EDITABLE = 'input, textarea, select, audio, video, [contenteditable]:not([contenteditable="false"])'
const PRESSABLE = 'button, summary, a[href], [role="button"]'

/** Open panels scroll and move with these keys themselves. */
const PANEL = '[data-reader-panel]'

/**
 * The page turn a key asks for. Used for the app's window and for the book's own document, where `instanceof`
 * does not work across frames. Keys with modifiers stay with the browser (Shift+arrows select text).
 */
export function pageTurn(e: KeyboardEvent): 'left' | 'right' | undefined {
  if (e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey || e.shiftKey) return undefined
  const target = e.target as Element | null
  if (target?.closest?.(EDITABLE + ', ' + PANEL)) return undefined
  if (e.key === 'ArrowLeft' || e.key === 'PageUp') return 'left'
  if (e.key === 'ArrowRight' || e.key === 'PageDown') return 'right'
  if (e.key === ' ' && !target?.closest?.(PRESSABLE)) return 'right'
  return undefined
}

export type ReaderCommand = 'search' | 'next' | 'previous' | 'bookmark' | 'marks' | 'contents' | 'appearance' | 'selection' | 'close'

const LETTERS: Record<string, ReaderCommand> = { b: 'bookmark', m: 'marks', t: 'contents', a: 'appearance', h: 'selection' }

/**
 * What a key asks for beyond turning pages. Letters work by their place on the keyboard when the layout has no Latin ones.
 * In a field only Escape and Ctrl+F count.
 */
export function readerCommand(e: KeyboardEvent): ReaderCommand | undefined {
  if (e.defaultPrevented || e.isComposing) return undefined
  if (e.key === 'Escape') return 'close'
  const latin = /^[a-z]$/i.test(e.key) ? e.key.toLowerCase() : /^[!-~]$/.test(e.key) ? '' : /^Key([A-Z])$/.exec(e.code)?.[1].toLowerCase()
  if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && latin === 'f') return 'search'
  if ((e.target as Element | null)?.closest?.(EDITABLE) || e.ctrlKey || e.metaKey || e.altKey) return undefined
  if (e.key === 'F3' || latin === 'n') return e.shiftKey ? 'previous' : 'next'
  if (e.key === '/') return 'search'
  return e.shiftKey || e.repeat || !latin ? undefined : LETTERS[latin]
}
