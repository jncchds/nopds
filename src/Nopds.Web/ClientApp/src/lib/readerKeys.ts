const EDITABLE = 'input, textarea, select, audio, video, [contenteditable]:not([contenteditable="false"])'
const PRESSABLE = 'button, summary, a[href], [role="button"]'

/**
 * The page turn a key asks for. Used for the app's window and for the book's own document, where `instanceof`
 * does not work across frames. Keys with modifiers stay with the browser (Shift+arrows select text).
 */
export function pageTurn(e: KeyboardEvent): 'left' | 'right' | undefined {
  if (e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey || e.shiftKey) return undefined
  const target = e.target as Element | null
  if (target?.closest?.(EDITABLE)) return undefined
  if (e.key === 'ArrowLeft' || e.key === 'PageUp') return 'left'
  if (e.key === 'ArrowRight' || e.key === 'PageDown') return 'right'
  if (e.key === ' ' && !target?.closest?.(PRESSABLE)) return 'right'
  return undefined
}
