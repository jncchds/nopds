import { useEffect, useRef, type KeyboardEvent, type ReactNode } from 'react'
import { Link } from 'react-router'
import { useTranslation } from 'react-i18next'
import { ALargeSmall, ArrowLeft, Bookmark, ChevronLeft, ChevronRight, List, Search, X } from 'lucide-react'
import clsx from 'clsx'
import type { Progress } from '../../api/types'
import type { BookSearch } from '../../hooks/useBookSearch'
import type { ReaderPanels, SideTab } from '../../hooks/useReaderPanels'
import { themeClass, type ShownTheme } from '../../lib/readerSettings'
import { ErrorBox, Spinner } from '../ui'
import { AppearancePanel } from './AppearancePanel'
import { SearchPanel, SearchSteps } from './SearchPanel'

export interface TocItem { label: string; href: string; subitems?: TocItem[] }

interface Props {
  bookId: number
  title?: string
  /** Second line of the header, such as the chapter. */
  subtitle?: string
  theme: ShownTheme
  panels: ReaderPanels
  /** Contents of the appearance panel. */
  appearance: ReactNode
  /** Contents of the marks panel; none without an account. */
  marks?: ReactNode
  /** None when the book has no text. */
  search?: BookSearch<unknown>
  /** There is a bookmark on the page being shown. */
  bookmarked?: boolean
  onBookmark?: () => void
  toc: TocItem[]
  /** The contents entry being read. */
  tocHref?: string
  onPick: (href: string) => void
  onTurn: (turn: 'left' | 'right') => void
  /** How far the book is read, 0 to 1. */
  fraction: number
  /** Shown before the percentage, such as page numbers. */
  position?: string
  loading: boolean
  error: unknown
  /** Something that did not work, while the book stays open. */
  notice?: string
  onNoticeClose?: () => void
  /** A newer position from another reader, to go to or to ignore. */
  elsewhere: Progress | null
  onGoThere: () => void
  onStayHere: () => void
  /** The book itself. */
  children: ReactNode
}

/** Header, side panels, page buttons and progress around an open book, the same for every format. */
export function ReaderFrame(props: Props) {
  const { bookId, title, subtitle, theme, panels, appearance, search, bookmarked, onBookmark, onTurn, fraction, position, loading, error, notice, onNoticeClose, elsewhere, onGoThere, onStayHere, children } = props
  const { t } = useTranslation()
  const { open } = panels
  const side = open !== 'appearance' ? open : null
  const main = useRef<HTMLDivElement>(null)

  // The panel that opens gets the focus; useReaderPanels gives it back.
  useEffect(() => {
    if (open) main.current?.querySelector<HTMLElement>('[data-reader-panel] [data-autofocus]')?.focus({ preventScroll: true })
  }, [open])

  const button = (icon: ReactNode, label: string, key: string, run: () => void, active: boolean, state: object) => (
    <button className={clsx('btn-ghost px-2 sm:px-2.5', active && 'bg-accent-faint text-accent')} onClick={run} aria-label={label} title={`${label} (${key})`} {...state}>{icon}</button>
  )

  return (
    <div className={clsx(themeClass(theme), 'fixed inset-0 z-40 flex flex-col bg-bg text-fg')}>
      <header className="flex h-12 shrink-0 items-center gap-0.5 border-b border-line px-1.5">
        <Link to={`/book/${bookId}`} className="btn-ghost px-2" aria-label={t('common.back')}>
          <ArrowLeft className="h-5 w-5" />
        </Link>
        <div className="min-w-0 flex-1 px-1">
          <div className="truncate text-sm font-medium">{title}</div>
          {subtitle && <div className="truncate text-xs muted">{subtitle}</div>}
        </div>
        {search && button(<Search className="h-5 w-5" />, t('reader.search'), '/', () => panels.toggle('search'), open === 'search', { 'aria-expanded': open === 'search' })}
        {onBookmark && button(
          <Bookmark className={clsx('h-5 w-5', bookmarked && 'fill-current')} />, t(bookmarked ? 'reader.bookmarkRemove' : 'reader.bookmarkAdd'), 'B', onBookmark, !!bookmarked, { 'aria-pressed': !!bookmarked },
        )}
        {button(<ALargeSmall className="h-5 w-5" />, t('reader.appearance'), 'A', () => panels.toggle('appearance'), open === 'appearance', { 'aria-expanded': open === 'appearance' })}
        {(props.toc.length > 0 || props.marks) && button(
          <List className="h-5 w-5" />, t(props.toc.length ? 'reader.toc' : 'reader.marks'), props.toc.length ? 'T' : 'M',
          () => (side === 'contents' || side === 'marks' ? panels.close() : panels.show(props.toc.length ? 'contents' : 'marks')), side === 'contents' || side === 'marks',
          { 'aria-expanded': side === 'contents' || side === 'marks' },
        )}
      </header>
      <div ref={main} className="relative flex min-h-0 flex-1">
        <button className="hidden w-12 items-center justify-center muted hover:text-accent sm:flex" onClick={() => onTurn('left')} aria-label={t('common.prev')}>
          <ChevronLeft className="h-6 w-6" />
        </button>
        {children}
        <button className="hidden w-12 items-center justify-center muted hover:text-accent sm:flex" onClick={() => onTurn('right')} aria-label={t('common.next')}>
          <ChevronRight className="h-6 w-6" />
        </button>
        {loading && (
          <div className="absolute inset-0 flex flex-col items-center justify-center gap-3 text-sm muted" role="status">
            <Spinner className="h-8 w-8" />
            {t('reader.opening')}
          </div>
        )}
        {error != null && (
          <div className="absolute inset-0 flex items-center justify-center p-6">
            <ErrorBox error={error} />
          </div>
        )}
        {search && side !== 'search' && search.current >= 0 && <SearchSteps search={search} onList={() => panels.show('search')} />}
        {notice && (
          <div className="absolute right-4 bottom-4 left-4 z-20 mx-auto flex max-w-md items-center gap-3 card p-3 text-sm" role="alert">
            <span className="flex-1">{notice}</span>
            <button className="btn-ghost px-2" onClick={onNoticeClose} aria-label={t('reader.close')}><X className="h-4 w-4" /></button>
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
        {side && <SidePanel {...props} tab={side} />}
        {open === 'appearance' && <AppearancePanel onClose={panels.close}>{appearance}</AppearancePanel>}
      </div>
      <footer className="flex h-8 shrink-0 items-center gap-3 px-4 text-xs muted">
        <div className="h-1 flex-1 overflow-hidden rounded bg-accent-faint">
          <div className="h-full bg-accent transition-all" style={{ width: `${fraction * 100}%` }} />
        </div>
        {position && <span className="tabular-nums">{position}</span>}
        <span className="tabular-nums">{Math.round(fraction * 100)}%</span>
      </footer>
    </div>
  )
}

/** Contents, marks and search share one panel: beside the text, or over it on a phone. */
function SidePanel({ tab, panels, toc, tocHref, onPick, marks, search }: Props & { tab: SideTab }) {
  const { t } = useTranslation()
  const tabs: [SideTab, string][] = []
  if (toc.length) tabs.push(['contents', t('reader.toc')])
  if (marks) tabs.push(['marks', t('reader.marks')])
  if (search) tabs.push(['search', t('reader.search')])

  const onKeyDown = (e: KeyboardEvent) => {
    const by = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0
    if (!by) return
    e.preventDefault()
    const next = tabs[(tabs.findIndex(([name]) => name === tab) + by + tabs.length) % tabs.length][0]
    panels.show(next)
    if (next !== 'search') document.getElementById(`reader-tab-${next}`)?.focus()
  }

  return (
    <section
      role="dialog" aria-label={tabs.find(([name]) => name === tab)?.[1]} data-reader-panel data-side-panel
      className="absolute inset-y-0 right-0 z-10 flex w-full flex-col bg-surface shadow-xl sm:w-96 sm:border-l sm:border-line"
    >
      <div className="flex shrink-0 items-center border-b border-line px-1.5">
        <div role="tablist" className="flex min-w-0 flex-1 overflow-x-auto" onKeyDown={onKeyDown}>
          {tabs.map(([name, label]) => (
            <button
              key={name} id={`reader-tab-${name}`} role="tab" aria-selected={name === tab} tabIndex={name === tab ? 0 : -1} onClick={() => panels.show(name)}
              data-autofocus={name === tab && name !== 'search' ? true : undefined}
              className={clsx('border-b-2 px-2.5 py-2.5 text-sm font-medium whitespace-nowrap -outline-offset-2', name === tab ? 'border-accent text-accent' : 'border-transparent muted hover:text-fg')}
            >
              {label}
            </button>
          ))}
        </div>
        <button className="btn-ghost px-2" onClick={panels.close} aria-label={t('reader.close')}><X className="h-5 w-5" /></button>
      </div>
      <div className="flex min-h-0 flex-1 flex-col" role="tabpanel" aria-labelledby={`reader-tab-${tab}`}>
        {tab === 'contents' && <Contents items={toc} current={tocHref} onPick={onPick} />}
        {tab === 'marks' && marks}
        {tab === 'search' && search && <SearchPanel search={search} />}
      </div>
    </section>
  )
}

function Contents({ items, current, onPick }: { items: TocItem[]; current?: string; onPick: (href: string) => void }) {
  const box = useRef<HTMLElement>(null)
  useEffect(() => {
    box.current?.querySelector('[aria-current="true"]')?.scrollIntoView({ block: 'center' })
  }, [])
  return <nav ref={box} className="min-h-0 flex-1 overflow-y-auto p-2"><TocList items={items} current={current} onPick={onPick} /></nav>
}

function TocList({ items, current, onPick, depth = 0 }: { items: TocItem[]; current?: string; onPick: (href: string) => void; depth?: number }) {
  return (
    <ul>
      {items.map((it, i) => (
        <li key={i}>
          <button
            className={clsx('w-full rounded px-2 py-1.5 text-left text-sm hover:bg-accent-faint', it.href === current && 'bg-accent-faint font-semibold text-accent')}
            style={{ paddingLeft: 8 + depth * 14 }} onClick={() => onPick(it.href)} aria-current={it.href === current}
          >
            {it.label}
          </button>
          {it.subitems && <TocList items={it.subitems} current={current} onPick={onPick} depth={depth + 1} />}
        </li>
      ))}
    </ul>
  )
}
