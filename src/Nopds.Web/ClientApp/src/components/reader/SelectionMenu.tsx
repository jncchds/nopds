import type { CSSProperties, ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Copy, Pencil, Search } from 'lucide-react'
import type { MarkColor } from '../../api/types'
import { ColorButtons } from './NoteEditor'

/** Next to a passage; on a phone at the bottom, clear of the system's own menu for selected text. */
export function NearText({ rect, width, height, children, ...props }: { rect: DOMRect; width: number; height: number; children: ReactNode; className: string; role: string; 'aria-label': string }) {
  const x = Math.max(8, Math.min(rect.left, window.innerWidth - width - 8))
  const below = rect.bottom + 8
  const y = below + height < window.innerHeight - 36 ? below : Math.max(56, rect.top - height - 8)
  return (
    <div
      {...props} data-selection-menu data-reader-panel style={{ '--x': `${x}px`, '--y': `${y}px`, '--w': `${width}px` } as CSSProperties}
      className={`fixed inset-x-2 bottom-10 z-30 rounded-xl border border-line bg-surface shadow-xl sm:inset-x-auto sm:top-(--y) sm:bottom-auto sm:left-(--x) sm:w-(--w) ${props.className}`}
    >
      {children}
    </div>
  )
}

interface Props {
  rect: DOMRect
  /** Without an account there are no highlights. */
  canMark: boolean
  onHighlight: (color: MarkColor) => void
  onNote: () => void
  onCopy: () => void
  onFind: () => void
}

/** What can be done with selected text. */
export function SelectionMenu({ rect, canMark, onHighlight, onNote, onCopy, onFind }: Props) {
  const { t } = useTranslation()
  const action = (icon: ReactNode, label: string, run: () => void) => (
    <button className="btn-ghost gap-1.5 px-2.5 text-[13px]" onClick={run} aria-label={label} title={label}>{icon}<span className="max-sm:hidden">{label}</span></button>
  )
  return (
    <NearText rect={rect} width={canMark ? 440 : 230} height={50} className="flex items-center justify-between gap-0.5 p-1.5 sm:justify-start" role="toolbar" aria-label={t('reader.selection')}>
      {/* Pressing a button must not take the selection away. */}
      <div className="contents" onPointerDown={(e) => e.preventDefault()} onMouseDown={(e) => e.preventDefault()}>
        {canMark && <ColorButtons onPick={onHighlight} />}
        {canMark && <span className="mx-1 h-6 w-px bg-line" />}
        {canMark && action(<Pencil className="h-4 w-4" />, t('reader.note'), onNote)}
        {action(<Copy className="h-4 w-4" />, t('common.copy'), onCopy)}
        {action(<Search className="h-4 w-4" />, t('reader.find'), onFind)}
      </div>
    </NearText>
  )
}
