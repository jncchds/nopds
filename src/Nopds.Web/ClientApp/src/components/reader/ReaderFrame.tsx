import { useState, type ReactNode } from 'react'
import { Link } from 'react-router'
import { useTranslation } from 'react-i18next'
import { ArrowLeft, ChevronLeft, ChevronRight, List } from 'lucide-react'
import type { Progress } from '../../api/types'
import { ErrorBox, Spinner } from '../ui'

export interface TocItem { label: string; href: string; subitems?: TocItem[] }

interface Props {
  bookId: number
  title?: string
  /** Second line of the header, such as the chapter. */
  subtitle?: string
  /** Buttons between the title and the contents. */
  tools: ReactNode
  toc: TocItem[]
  onPick: (href: string) => void
  onTurn: (turn: 'left' | 'right') => void
  /** How far the book is read, 0 to 1. */
  fraction: number
  /** Shown before the percentage, such as page numbers. */
  position?: string
  loading: boolean
  error: unknown
  /** A newer position from another reader, to go to or to ignore. */
  elsewhere: Progress | null
  onGoThere: () => void
  onStayHere: () => void
  /** The book itself. */
  children: ReactNode
}

/** Header, contents, page buttons and progress around an open book, the same for every format. */
export function ReaderFrame({ bookId, title, subtitle, tools, toc, onPick, onTurn, fraction, position, loading, error, elsewhere, onGoThere, onStayHere, children }: Props) {
  const { t } = useTranslation()
  const [tocOpen, setTocOpen] = useState(false)
  return (
    <div className="fixed inset-0 z-40 flex flex-col bg-bg">
      <header className="flex h-12 items-center gap-2 border-b border-line px-2">
        <Link to={`/book/${bookId}`} className="btn-ghost px-2" aria-label={t('common.back')}>
          <ArrowLeft className="h-5 w-5" />
        </Link>
        <div className="min-w-0 flex-1">
          <div className="truncate text-sm font-medium">{title}</div>
          {subtitle && <div className="truncate text-xs muted">{subtitle}</div>}
        </div>
        {tools}
        {toc.length > 0 && (
          <button className="btn-ghost px-2" onClick={() => setTocOpen((v) => !v)} aria-label={t('reader.toc')} aria-expanded={tocOpen}>
            <List className="h-5 w-5" />
          </button>
        )}
      </header>
      <div className="relative flex min-h-0 flex-1">
        <button className="hidden w-12 items-center justify-center muted hover:text-accent sm:flex" onClick={() => onTurn('left')} aria-label={t('common.prev')}>
          <ChevronLeft className="h-6 w-6" />
        </button>
        {children}
        <button className="hidden w-12 items-center justify-center muted hover:text-accent sm:flex" onClick={() => onTurn('right')} aria-label={t('common.next')}>
          <ChevronRight className="h-6 w-6" />
        </button>
        {loading && (
          <div className="absolute inset-0 flex items-center justify-center">
            <Spinner className="h-8 w-8" />
          </div>
        )}
        {error != null && (
          <div className="absolute inset-0 flex items-center justify-center p-6">
            <ErrorBox error={error} />
          </div>
        )}
        {elsewhere && (
          <div className="absolute right-4 bottom-4 left-4 z-10 mx-auto flex max-w-md flex-wrap items-center justify-between gap-3 card p-3 text-sm" role="status">
            <span>{t('reader.movedOn', { percent: Math.round(elsewhere.progress * 100) })}</span>
            <div className="flex gap-2">
              <button className="btn-ghost" onClick={onStayHere}>{t('reader.stayHere')}</button>
              <button className="btn-primary" onClick={onGoThere}>{t('reader.goThere')}</button>
            </div>
          </div>
        )}
        {tocOpen && (
          <nav className="absolute inset-y-0 right-0 z-10 w-80 max-w-full overflow-y-auto border-l border-line bg-surface p-3 shadow-xl">
            <TocList items={toc} onPick={(href) => { onPick(href); setTocOpen(false) }} />
          </nav>
        )}
      </div>
      <footer className="flex h-8 items-center gap-3 px-4 text-xs muted">
        <div className="h-1 flex-1 overflow-hidden rounded bg-accent-faint">
          <div className="h-full bg-accent transition-all" style={{ width: `${fraction * 100}%` }} />
        </div>
        {position && <span className="tabular-nums">{position}</span>}
        <span className="tabular-nums">{Math.round(fraction * 100)}%</span>
      </footer>
    </div>
  )
}

function TocList({ items, onPick, depth = 0 }: { items: TocItem[]; onPick: (href: string) => void; depth?: number }) {
  return (
    <ul>
      {items.map((it, i) => (
        <li key={i}>
          <button className="w-full rounded px-2 py-1.5 text-left text-sm hover:bg-accent-faint" style={{ paddingLeft: 8 + depth * 14 }} onClick={() => onPick(it.href)}>
            {it.label}
          </button>
          {it.subitems && <TocList items={it.subitems} onPick={onPick} depth={depth + 1} />}
        </li>
      ))}
    </ul>
  )
}
