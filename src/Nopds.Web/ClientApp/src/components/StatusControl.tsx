import { useCallback, useEffect, useLayoutEffect, useRef, useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import clsx from 'clsx'
import { Bookmark, BookmarkPlus, BookOpen, Check, ChevronDown, History, X } from 'lucide-react'
import { api } from '../api/client'
import type { BookSummary, ReadingStatus } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { useDismiss } from '../hooks/useDismiss'
import { useSetStatus, useShelfChange, useShelfError, useShelvesOf } from '../hooks/useShelves'
import { Spinner } from './ui'

const STATUSES = ['wantToRead', 'reading', 'finished', 'none'] as const
const ICONS = { wantToRead: Bookmark, reading: BookOpen, finished: Check, none: X }

interface Props {
  book: BookSummary
  /** `full`: with a label, one click plans the book. `icon`: a button for list cards. `cover`: a small button over a cover. */
  look: 'full' | 'icon' | 'cover'
  /** Offers to take the book out of the history. */
  onForget?: () => void
}

/** Sets a book's status and the shelves it is on. Nothing for anonymous visitors. */
export function StatusControl({ book, look, onForget }: Props) {
  const { t } = useTranslation()
  const { user } = useAuth()
  const [open, setOpen] = useState(false)
  const ref = useRef<HTMLDivElement>(null)
  const opener = useRef<HTMLButtonElement>(null)
  const set = useSetStatus(book.id)
  const close = useCallback((byKey: boolean) => {
    setOpen(false)
    if (byKey) opener.current?.focus()
  }, [])
  useDismiss(ref, open, close)
  if (!user) return null

  const status = book.reading?.status ?? 'none'
  const Icon = status === 'none' ? BookmarkPlus : ICONS[status]
  const chosen = status !== 'none' && 'border-accent bg-accent-faint text-accent hover:text-accent'
  const toggle = {
    ref: opener,
    type: 'button' as const,
    onClick: () => setOpen((v) => !v),
    'aria-haspopup': 'dialog' as const,
    'aria-expanded': open,
  }
  const name = status === 'none' ? t('status.control') : `${t('status.control')}: ${t(`status.${status}`)}`

  return (
    <div
      ref={ref}
      className={clsx('inline-flex', look === 'cover' ? 'absolute right-1.5 bottom-2' : 'relative')}
      onBlur={(e) => e.relatedTarget && !ref.current?.contains(e.relatedTarget) && setOpen(false)}
    >
      {look === 'full' && (
        <>
          <button
            type="button"
            className={clsx('btn-secondary rounded-r-none', chosen)}
            disabled={set.isPending}
            onClick={() => (status === 'none' ? set.mutate('wantToRead') : setOpen((v) => !v))}
          >
            <Icon className="h-4 w-4" /> {t(`status.${status === 'none' ? 'wantToRead' : status}`)}
          </button>
          <button {...toggle} className={clsx('btn-secondary -ml-px rounded-l-none px-1.5', chosen, open && 'border-accent')} aria-label={name} title={t('status.control')}>
            <ChevronDown className={clsx('h-4 w-4 transition-transform', open && 'rotate-180')} />
          </button>
        </>
      )}
      {look === 'icon' && (
        <button {...toggle} className={clsx('btn-secondary px-2.5', chosen)} aria-label={name} title={name}><Icon className="h-4 w-4" /></button>
      )}
      {look === 'cover' && (
        <button {...toggle} className="grid h-7 w-7 place-items-center rounded-md bg-black/65 text-white hover:bg-black/85" aria-label={name} title={name}>
          <Icon className="h-4 w-4" />
        </button>
      )}
      {open && (
        <Panel
          book={book}
          status={status}
          error={set.error}
          onStatus={(s) => set.mutate(s, { onSuccess: () => close(true) })}
          onForget={onForget && (() => {
            onForget()
            close(true)
          })}
        />
      )}
    </div>
  )
}

function Panel({ book, status, error, onStatus, onForget }: {
  book: BookSummary
  status: ReadingStatus
  error: unknown
  onStatus: (status: ReadingStatus) => void
  onForget?: () => void
}) {
  const { t } = useTranslation()
  const ref = useRef<HTMLDivElement>(null)
  const [shift, setShift] = useState(0)
  const [name, setName] = useState('')
  const lists = useShelvesOf(book.id)
  const message = useShelfError()
  const put = useShelfChange(({ shelf, on }: { shelf: number; on: boolean }) => api(`/shelves/${shelf}/books/${book.id}`, { method: on ? 'PUT' : 'DELETE' }))
  const create = useShelfChange((shelf: string) => api('/shelves', { method: 'POST', json: { name: shelf, book: book.id } }))
  const failed = error ?? put.error ?? create.error ?? lists.error
  const loaded = !!lists.data

  // Starts at the button's left edge and moves left as far as the page needs.
  useLayoutEffect(() => {
    const el = ref.current
    const page = document.getElementById('main')?.getBoundingClientRect()
    if (!el || !page) return
    const { left, right } = el.getBoundingClientRect()
    setShift(Math.max(page.left + 8 - left, Math.min(0, page.right - 16 - right)))
  }, [])

  // Braces, because newer browsers return a promise from scrollIntoView and React takes a returned value for a cleanup.
  useEffect(() => {
    ref.current?.querySelector('button')?.focus({ preventScroll: true })
  }, [])
  useEffect(() => {
    ref.current?.scrollIntoView({ block: 'nearest' })
  }, [loaded])

  const submit = (e: FormEvent) => {
    e.preventDefault()
    if (name.trim() && !create.isPending) create.mutate(name, { onSuccess: () => setName('') })
  }

  return (
    <div
      ref={ref}
      role="dialog"
      aria-label={t('status.control')}
      style={{ left: shift }}
      className="card absolute top-full z-30 mt-1 w-[min(17rem,calc(100vw-5rem))] scroll-my-4 py-1.5 text-left shadow-lg"
    >
      <Heading>{t('status.label')}</Heading>
      {STATUSES.map((s) => {
        const Icon = ICONS[s]
        return (
          <button
            key={s}
            type="button"
            aria-pressed={s === status}
            onClick={() => onStatus(s)}
            className={clsx(
              'flex w-full items-center gap-2.5 px-3.5 py-1.5 text-sm hover:bg-accent-faint',
              s === 'none' ? 'text-muted' : s === status && 'bg-accent-faint font-semibold text-accent',
            )}
          >
            <Icon className="h-4 w-4 shrink-0" />
            <span className="flex-1 text-left">{t(`status.${s}`)}</span>
            {s === status && s !== 'none' && <Check className="h-4 w-4 shrink-0" />}
          </button>
        )
      })}
      <div className="my-1.5 h-px bg-line" />
      <Heading>{t('shelves.label')}</Heading>
      {lists.isLoading && <div className="px-3.5 py-1.5"><Spinner className="h-4 w-4" /></div>}
      <div className="max-h-52 overflow-y-auto">
        {lists.data?.shelves.map((s) => (
          <label key={s.id} className="flex cursor-pointer items-center gap-2.5 px-3.5 py-1.5 text-sm hover:bg-accent-faint">
            <input
              type="checkbox"
              className="h-4 w-4 shrink-0 accent-accent"
              // Shows the choice while it is being saved.
              checked={put.isPending && put.variables.shelf === s.id ? put.variables.on : s.contains}
              disabled={put.isPending}
              onChange={(e) => put.mutate({ shelf: s.id, on: e.target.checked })}
            />
            <span className="min-w-0 truncate" title={s.name}>{s.name}</span>
          </label>
        ))}
      </div>
      <form onSubmit={submit} className="flex gap-1.5 px-3 py-1.5">
        <input
          className="input min-w-0 flex-1"
          value={name}
          maxLength={100}
          onChange={(e) => setName(e.target.value)}
          placeholder={t('shelves.new')}
          aria-label={t('shelves.new')}
        />
        <button className="btn-secondary" disabled={!name.trim() || create.isPending}>{t('shelves.add')}</button>
      </form>
      {!!failed && <p role="alert" className="px-3.5 pb-1 text-xs text-danger">{message(failed)}</p>}
      {onForget && (
        <>
          <div className="my-1.5 h-px bg-line" />
          <button type="button" onClick={onForget} className="flex w-full items-center gap-2.5 px-3.5 py-1.5 text-left text-sm text-muted hover:bg-accent-faint">
            <History className="h-4 w-4 shrink-0" /> {t('shelf.remove')}
          </button>
        </>
      )}
    </div>
  )
}

function Heading({ children }: { children: string }) {
  return <div className="px-3.5 pt-1 pb-0.5 text-[0.7rem] font-bold tracking-wider text-muted uppercase">{children}</div>
}
