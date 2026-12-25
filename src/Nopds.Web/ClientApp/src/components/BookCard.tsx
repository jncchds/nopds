import { Link } from 'react-router'
import { useTranslation } from 'react-i18next'
import clsx from 'clsx'
import { Lock } from 'lucide-react'
import type { BookSummary } from '../api/types'
import { useViewMode } from '../hooks/useViewMode'
import { useReadable } from '../hooks/useReadable'
import { shownProgress } from '../lib/cachedBooks'
import { displayName, formatSize } from '../lib/format'
import { Cover } from './Cover'
import { DownloadButton } from './DownloadButton'
import { StatusControl } from './StatusControl'

/** Books being picked from a list. */
export interface Selection { ids: ReadonlySet<number>; toggle: (id: number) => void }

/** Cover tile for the grid view. */
export function BookTile({ book, selection, isNew }: { book: BookSummary; selection?: Selection; isNew?: boolean }) {
  const { t } = useTranslation()
  const series = book.series[0]
  const status = book.reading?.status ?? 'none'
  const progress = shownProgress(book)
  return (
    <div className="group relative min-w-0" title={book.title}>
      <div className="relative transition-transform duration-200 group-hover:-translate-y-0.5">
        <Link to={`/book/${book.id}`} className="block" tabIndex={-1} aria-hidden><Cover book={book} labelled={isNew || book.upload?.isPrivate || book.editions > 1} /></Link>
        {status !== 'none' && (
          <span className="pointer-events-none absolute bottom-2 left-1.5 max-w-[calc(100%-3rem)] truncate rounded bg-black/65 px-1.5 py-0.5 text-[11px] font-semibold text-white">
            {status === 'finished' && '✓ '}
            {status === 'reading' && progress !== undefined ? `${Math.round(progress * 100)}%` : t(`status.${status}`)}
          </span>
        )}
        {book.upload?.isPrivate && (
          <span className="absolute top-1.5 left-1.5 rounded bg-black/65 p-1 text-white" title={t('upload.isPrivate')}>
            <Lock className="h-3 w-3" />
          </span>
        )}
        {isNew && <span className={clsx('absolute top-1.5 rounded bg-accent px-1.5 py-0.5 text-[10px] font-bold text-accent-contrast uppercase', book.upload?.isPrivate ? 'left-8' : 'left-1.5')}>{t('follows.new')}</span>}
        {book.editions > 1 && (
          <span className="absolute top-1.5 right-1.5 rounded bg-black/65 px-1.5 py-0.5 text-[10px] text-white" title={t('book.editions', { count: book.editions })}>
            ×{book.editions}
          </span>
        )}
        {progress !== undefined && (
          <div className="pointer-events-none absolute inset-x-0 bottom-0 h-1 bg-black/30">
            <div className="h-full bg-accent" style={{ width: `${Math.round(progress * 100)}%` }} />
          </div>
        )}
        {!selection && <StatusControl book={book} look="cover" />}
      </div>
      <Link to={`/book/${book.id}`} className="mt-2 block space-y-0.5">
        <div className="line-clamp-2 text-sm leading-snug font-semibold group-hover:text-accent">{book.title}</div>
        <div className="line-clamp-1 text-xs muted">{book.authors.map((a) => displayName(a.name)).join(', ') || t('book.unknownAuthor')}</div>
        {series && <div className="line-clamp-1 text-xs muted">{series.name}{series.number > 0 && ` #${series.number}`}</div>}
      </Link>
      {selection && (
        <label className="absolute inset-0 z-10 cursor-pointer">
          <input
            type="checkbox"
            className="absolute top-2 left-2 h-5 w-5 accent-accent"
            aria-label={book.title}
            checked={selection.ids.has(book.id)}
            onChange={() => selection.toggle(book.id)}
          />
        </label>
      )}
    </div>
  )
}

/** ABook-style list card: cover, title, pills, annotation, actions on the right. */
export function BookRow({ book, selection, isNew }: { book: BookSummary; selection?: Selection; isNew?: boolean }) {
  const { t } = useTranslation()
  const readable = useReadable()
  const status = book.reading?.status ?? 'none'
  const progress = shownProgress(book)
  return (
    <div className="card flex flex-wrap items-start gap-x-4 gap-y-3 px-4 py-4 transition-colors hover:border-accent sm:flex-nowrap sm:px-6">
      {selection && (
        <input
          type="checkbox"
          className="mt-1 h-5 w-5 shrink-0 accent-accent"
          aria-label={book.title}
          checked={selection.ids.has(book.id)}
          onChange={() => selection.toggle(book.id)}
        />
      )}
      <Link to={`/book/${book.id}`} className="w-14 shrink-0 sm:w-16" tabIndex={-1} aria-hidden>
        <Cover book={book} compact />
      </Link>
      <div className="min-w-0 flex-1 basis-1/2">
        <Link to={`/book/${book.id}`} className="mb-1 block text-[1.05rem] leading-snug font-bold hover:text-accent">{book.title}</Link>
        <div className="mb-1 text-sm muted">
          {book.authors.length === 0 ? t('book.unknownAuthor') : book.authors.map((a, i) => (
            <span key={a.id}>{i > 0 && ', '}<Link to={`/authors/${a.id}`} className="hover:text-accent">{displayName(a.name)}</Link></span>
          ))}
          {book.series.map((s) => (
            <span key={s.id}> · <Link to={`/series/${s.id}`} className="italic hover:text-accent">{s.name}{s.number > 0 && ` #${s.number}`}</Link></span>
          ))}
        </div>
        <div className="mb-1.5 flex flex-wrap gap-1.5">
          {isNew && <span className="rounded-full bg-accent px-2 py-0.5 text-xs font-bold text-accent-contrast">{t('follows.new')}</span>}
          {status !== 'none' && (
            <span className={clsx('font-semibold', status === 'finished' ? 'pill-leaf' : 'chip')}>
              {t(`status.${status}`)}
              {status === 'reading' && progress !== undefined && ` · ${Math.round(progress * 100)}%`}
            </span>
          )}
          {book.genres.slice(0, 3).map((g) => <Link key={g.id} to={`/genres/${g.section}?genre=${g.id}`} className="chip">{g.name}</Link>)}
          {book.lang && <span className="pill-muted">{book.lang}</span>}
          <span className="pill-leaf uppercase">{book.format}</span>
          {book.upload?.isPrivate && <span className="pill-muted flex items-center gap-1"><Lock className="h-3 w-3" /> {t('upload.isPrivate')}</span>}
        </div>
        {book.annotation && <p className="line-clamp-3 text-sm leading-relaxed muted">{book.annotation}</p>}
        {progress !== undefined && (
          <div className="mt-2 h-1 max-w-xs overflow-hidden rounded bg-accent-faint">
            <div className="h-full bg-accent" style={{ width: `${Math.round(progress * 100)}%` }} />
          </div>
        )}
      </div>
      <div className="flex w-full shrink-0 flex-wrap items-center justify-end gap-2 sm:w-auto sm:flex-col sm:flex-nowrap sm:items-end">
        <span className="mr-auto text-xs sm:mr-0 whitespace-nowrap muted">
          {formatSize(book.fileSize)}
          {book.editions > 1 && ` · ${t('book.editions', { count: book.editions })}`}
        </span>
        {readable(book.format) && <Link to={`/read/${book.id}`} className="btn-primary">{t('book.read')} →</Link>}
        <div className="flex gap-1.5">
          <StatusControl book={book} look="icon" />
          <DownloadButton book={book} compact />
        </div>
      </div>
    </div>
  )
}

export function BookGrid({ books, mode, selection, fresh }: { books: BookSummary[]; mode?: 'list' | 'grid'; selection?: Selection; fresh?: ReadonlySet<number> }) {
  const [stored] = useViewMode()
  const view = mode ?? stored
  return view === 'grid' ? (
    <div className="grid grid-cols-[repeat(auto-fill,minmax(8.5rem,1fr))] gap-x-4 gap-y-6">
      {books.map((b) => <BookTile key={b.id} book={b} selection={selection} isNew={fresh?.has(b.id)} />)}
    </div>
  ) : (
    <div className="flex flex-col gap-3">
      {books.map((b) => <BookRow key={b.id} book={b} selection={selection} isNew={fresh?.has(b.id)} />)}
    </div>
  )
}

export function ViewToggle() {
  const { t } = useTranslation()
  const [mode, setMode] = useViewMode()
  return (
    <div className="inline-flex overflow-hidden rounded-md border border-line text-sm" role="group" aria-label={t('view.label')}>
      {(['list', 'grid'] as const).map((m) => (
        <button
          key={m}
          onClick={() => setMode(m)}
          aria-pressed={mode === m}
          className={clsx('px-2.5 py-1', mode === m ? 'bg-accent-faint text-accent' : 'text-muted hover:text-fg')}
        >
          {m === 'list' ? '☰' : '▦'} <span className="sr-only sm:not-sr-only">{t(`view.${m}`)}</span>
        </button>
      ))}
    </div>
  )
}
