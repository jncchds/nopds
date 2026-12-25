import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Bookmark, Download, Ellipsis, Pencil, Trash2 } from 'lucide-react'
import clsx from 'clsx'
import type { BookMark, MarkColor } from '../../api/types'
import { formatDate } from '../../lib/format'
import { NoteEditor } from './NoteEditor'
import { MARK_COLORS } from './markColors'

interface Props {
  marks: BookMark[]
  /** Marks whose place this copy of the book does not have. */
  missing: ReadonlySet<number>
  onPick: (mark: BookMark) => void
  onEdit: (id: number, values: { color?: MarkColor; note?: string }) => Promise<void>
  onDelete: (mark: BookMark) => void
  onExport: () => void
  /** Shown instead of the chapter alone, such as the page. */
  place?: (mark: BookMark) => string
}

type Shown = 'all' | BookMark['kind']

/** Bookmarks and highlights in the order of the book. Everything in them is shown as plain text. */
export function MarksPanel({ marks, missing, onPick, onEdit, onDelete, onExport, place }: Props) {
  const { t } = useTranslation()
  const [shown, setShown] = useState<Shown>('all')
  const [picked, setPicked] = useState(0)
  const [menu, setMenu] = useState(0)
  const [editing, setEditing] = useState(0)
  const count = (kind: BookMark['kind']) => marks.filter((m) => m.kind === kind).length
  const highlights = count('highlight')
  const filters: [Shown, string][] = [
    ['all', t('reader.marksAll', { count: marks.length })],
    ['bookmark', t('reader.marksBookmarks', { count: marks.length - highlights })],
    ['highlight', t('reader.marksHighlights', { count: highlights })],
  ]
  const active = highlights ? shown : 'all'
  const list = marks.filter((m) => active === 'all' || m.kind === active)
  const found = list.filter((m) => !missing.has(m.id))
  const lost = list.filter((m) => missing.has(m.id))

  const item = (mark: BookMark) => (
    <li key={mark.id} className={clsx('border-b border-line', mark.id === picked && 'bg-accent-faint')}>
      <div className="flex">
        <button
          className="min-w-0 flex-1 px-3 py-2.5 text-left -outline-offset-2 enabled:hover:bg-accent-faint" disabled={missing.has(mark.id)} aria-current={mark.id === picked}
          onClick={() => { setPicked(mark.id); onPick(mark) }}
        >
          <Mark mark={mark} place={place?.(mark) ?? mark.chapter} withNote={editing !== mark.id} />
        </button>
        <button
          className="btn-ghost m-1 self-start px-2" onClick={() => setMenu(menu === mark.id ? 0 : mark.id)} aria-expanded={menu === mark.id} aria-label={t('reader.markActions')}
        >
          <Ellipsis className="h-5 w-5" />
        </button>
      </div>
      {menu === mark.id && editing !== mark.id && (
        <div className="flex justify-end gap-1 px-2 pb-2">
          {mark.kind === 'highlight' && (
            <button className="btn-ghost px-2.5" onClick={() => { setEditing(mark.id); setMenu(0) }}><Pencil className="h-4 w-4" />{t('reader.editNote')}</button>
          )}
          <button className="btn-ghost px-2.5 hover:text-danger" onClick={() => onDelete(mark)}><Trash2 className="h-4 w-4" />{t('common.delete')}</button>
        </div>
      )}
      {editing === mark.id && (
        <div className="px-3 pb-3">
          <NoteEditor
            color={mark.color} note={mark.note} onCancel={() => setEditing(0)}
            onSave={async (values) => { await onEdit(mark.id, values); setEditing(0) }}
          />
        </div>
      )}
    </li>
  )

  return (
    <>
      {marks.length > 0 && (
        <div className="flex flex-wrap items-center gap-2 border-b border-line px-3 py-2.5">
          <div className="flex flex-1 flex-wrap gap-1.5">
            {highlights > 0 && filters.map(([kind, label]) => (
              <button
                key={kind} onClick={() => setShown(kind)} aria-pressed={kind === active}
                className={clsx('rounded-full border px-2.5 py-0.5 text-xs whitespace-nowrap', kind === active ? 'border-transparent bg-accent-faint text-accent' : 'border-line muted hover:text-fg')}
              >
                {label}
              </button>
            ))}
          </div>
          {highlights > 0 && <button className="btn-secondary px-2.5 text-[13px]" onClick={onExport} title={t('reader.exportHint')}><Download className="h-4 w-4" />{t('reader.export')}</button>}
        </div>
      )}
      <div className="min-h-0 flex-1 overflow-y-auto">
        {marks.length === 0 && <p className="px-6 py-10 text-center text-sm muted">{t(place ? 'reader.noBookmarks' : 'reader.noMarks')}</p>}
        <ul>{found.map(item)}</ul>
        {lost.length > 0 && (
          <>
            <h3 className="px-3 pt-4 pb-1 text-xs font-semibold muted">{t('reader.marksMissing')}</h3>
            <ul>{lost.map(item)}</ul>
          </>
        )}
      </div>
    </>
  )
}

function Mark({ mark, place, withNote }: { mark: BookMark; place?: string; withNote: boolean }) {
  const { t, i18n } = useTranslation()
  return (
    <>
      {mark.kind === 'bookmark' ? (
        <span className="flex items-center gap-2 text-sm"><Bookmark className="h-4 w-4 text-accent" aria-hidden />{t('reader.bookmark')}</span>
      ) : (
        <span className="line-clamp-6 border-l-3 pl-2.5 font-serif text-sm whitespace-pre-line" style={{ borderColor: MARK_COLORS[mark.color] }}>{mark.quote}</span>
      )}
      {withNote && mark.note && <span className="mt-1.5 block rounded-md bg-surface-2 px-2.5 py-1.5 text-[13px] whitespace-pre-line wrap-anywhere">{mark.note}</span>}
      <span className="mt-1 block text-xs muted">{[place, `${Math.round(mark.progress * 100)}%`, formatDate(mark.createdAt, i18n.language)].filter(Boolean).join(' · ')}</span>
    </>
  )
}
