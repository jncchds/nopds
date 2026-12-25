import { useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Trash2 } from 'lucide-react'
import clsx from 'clsx'
import type { MarkColor } from '../../api/types'
import { MARK_COLORS } from './markColors'

const MAX_NOTE = 5000

/** Round buttons for the colors of a highlight. */
export function ColorButtons({ value, onPick }: { value?: MarkColor; onPick: (color: MarkColor) => void }) {
  const { t } = useTranslation()
  const names: Record<MarkColor, string> = { yellow: t('reader.yellow'), green: t('reader.green'), blue: t('reader.blue'), pink: t('reader.pink') }
  return (Object.keys(MARK_COLORS) as MarkColor[]).map((color) => (
    <button
      key={color} type="button" className="flex h-9 w-9 items-center justify-center rounded-md hover:bg-accent-faint" onClick={() => onPick(color)}
      aria-label={value ? names[color] : t('reader.highlightIn', { color: names[color] })} title={names[color]} aria-pressed={value && value === color}
    >
      <span className={clsx('h-5.5 w-5.5 rounded-full', value === color && 'ring-2 ring-accent ring-offset-2 ring-offset-surface')} style={{ background: MARK_COLORS[color] }} />
    </button>
  ))
}

interface Props {
  color: MarkColor
  note?: string
  /** Stays open with the reason when saving fails. */
  onSave: (values: { color: MarkColor; note: string }) => Promise<void>
  onCancel: () => void
  onDelete?: () => void
}

/** Color and note of a highlight. */
export function NoteEditor({ color: savedColor, note, onSave, onCancel, onDelete }: Props) {
  const { t } = useTranslation()
  const [color, setColor] = useState(savedColor)
  const [text, setText] = useState(note ?? '')
  const [busy, setBusy] = useState(false)
  const [failed, setFailed] = useState(false)
  const field = useRef<HTMLTextAreaElement>(null)
  useEffect(() => { field.current?.focus({ preventScroll: true }) }, [])

  const save = async () => {
    setBusy(true)
    setFailed(false)
    try {
      await onSave({ color, note: text })
    } catch {
      setFailed(true)
      setBusy(false)
    }
  }

  return (
    <form onSubmit={(e) => { e.preventDefault(); void save() }}>
      <div className="-ml-1.5 flex items-center">
        <ColorButtons value={color} onPick={setColor} />
        <span className="flex-1" />
        {onDelete && <button type="button" className="btn-ghost px-2 hover:text-danger" onClick={onDelete} aria-label={t('reader.deleteHighlight')} title={t('reader.deleteHighlight')}><Trash2 className="h-5 w-5" /></button>}
      </div>
      <textarea
        ref={field} className="input my-2 min-h-21 resize-y" value={text} maxLength={MAX_NOTE} onChange={(e) => setText(e.target.value)} aria-label={t('reader.note')} placeholder={t('reader.noteHint')}
        onKeyDown={(e) => {
          if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) void save()
          if (e.key === 'Escape') {
            e.stopPropagation()
            e.nativeEvent.stopImmediatePropagation()
            onCancel()
          }
        }}
      />
      {failed && <p className="mb-2 text-sm text-danger" role="alert">{t('reader.notSaved')}</p>}
      <div className="flex justify-end gap-2">
        <button type="button" className="btn-ghost" onClick={onCancel}>{t('common.cancel')}</button>
        <button className="btn-primary" disabled={busy}>{t('common.save')}</button>
      </div>
    </form>
  )
}
