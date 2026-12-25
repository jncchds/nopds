import { useCallback, useEffect, useRef, useState } from 'react'
import { Link, useParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import { useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, ChevronLeft, ChevronRight, List, Minus, Plus } from 'lucide-react'
import { api, ApiError, apiBlob } from '../api/client'
import { useBook, useConfig } from '../api/hooks'
import type { Progress } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { ErrorBox, Spinner } from '../components/ui'
import { readerSource } from '../lib/format'
import { parseKoreaderPosition, resolveKoreaderPosition, toKoreaderPosition } from '../lib/koreaderPosition'
import { ProgressSaver } from '../lib/progressSaver'
import { pageTurn } from '../lib/readerKeys'

interface TocItem { label: string; href: string; subitems?: TocItem[] }
interface FoliateView extends HTMLElement {
  open(book: File | Blob): Promise<void>
  init(opts: { lastLocation?: string; showTextStart?: boolean }): Promise<void>
  /** Resolves to undefined when the target cannot be shown. */
  goTo(target: string): Promise<unknown>
  goToFraction(fraction: number): Promise<void>
  getCFI(index: number, range?: Range): string
  lastLocation?: { fraction?: number; cfi: string; range?: Range | null; tocItem?: { label: string } }
  goLeft(): Promise<void>
  goRight(): Promise<void>
  book: { toc?: TocItem[]; dir?: string; sections: { createDocument?: () => Promise<Document> }[] }
  renderer: HTMLElement & { setStyles(css: string): void }
}

interface Relocation { reason?: string; index: number; range?: Range | null }

const FONT_SIZES = [85, 100, 115, 130, 150]

/** Shows a saved position: the exact place when it can be found, else the percentage, else the start of the text. */
async function showPosition(v: FoliateView, p: Progress | undefined) {
  const before = v.lastLocation
  const target = p?.location ?? (await koreaderCfi(v, p?.koreaderPosition))
  if (target && (await v.goTo(target)) && v.lastLocation !== before) return
  if (p && p.progress > 0) {
    try {
      return await v.goToFraction(p.progress)
    } catch {
      // Not every format can be divided this way.
    }
  }
  await v.init({ showTextStart: true })
}

async function koreaderCfi(v: FoliateView, position: string | undefined): Promise<string | undefined> {
  const parsed = parseKoreaderPosition(position)
  if (!parsed) return undefined
  try {
    const doc = await v.book.sections[parsed.index]?.createDocument?.()
    const range = doc && resolveKoreaderPosition(doc, parsed)
    return range && v.getCFI(parsed.index, range)
  } catch {
    return undefined
  }
}

/**
 * In-browser reader based on foliate-js (EPUB, FB2, MOBI/AZW3, CBZ natively; DOCX, ODT, RTF, TXT, ...
 * through the server's EPUB conversion). Position is saved per user and shared with KOReader (EPUB).
 */
export default function Reader() {
  const { id } = useParams()
  const bookId = Number(id)
  const { t } = useTranslation()
  const { user } = useAuth()
  const book = useBook(bookId)
  const config = useConfig()
  const host = useRef<HTMLDivElement>(null)
  const view = useRef<FoliateView | null>(null)
  const [error, setError] = useState<unknown>(null)
  const [loading, setLoading] = useState(true)
  const [fraction, setFraction] = useState(0)
  const [toc, setToc] = useState<TocItem[]>([])
  const [tocOpen, setTocOpen] = useState(false)
  const [chapter, setChapter] = useState('')
  const [fontSize, setFontSize] = useState(() => Number(localStorage.getItem('nopds.reader.font') ?? 100))
  const qc = useQueryClient()
  const saver = useRef<ProgressSaver | null>(null)
  /** The app itself is moving the book to a saved position; such moves are not saved. */
  const restoring = useRef(false)
  const [elsewhere, setElsewhere] = useState<Progress | null>(null)

  const applyStyles = useCallback(() => {
    const dark = document.documentElement.classList.contains('dark')
    view.current?.renderer.setStyles?.(`
      html { color-scheme: ${dark ? 'dark' : 'light'}; }
      body { font-size: ${fontSize}% !important; line-height: 1.5; ${dark ? 'color: #e7e5e4 !important; background: #0c0a09 !important;' : ''} }
      ${dark ? 'a { color: #eaaf5c !important; }' : ''}
    `)
  }, [fontSize])

  const onKey = useCallback((e: KeyboardEvent) => {
    const turn = pageTurn(e)
    if (!turn || !view.current) return
    e.preventDefault()
    void (turn === 'left' ? view.current.goLeft() : view.current.goRight())
  }, [])

  useEffect(() => {
    let cancelled = false
    const container = host.current
    if (!container || !book.data || !config.data) return
    const { fileName, format, title } = book.data.book
    const converted = readerSource(format, config.data.readerConversions) === 'epub'
    ;(async () => {
      try {
        await import('foliate-js/view.js')
        const [blob, progress] = await Promise.all([
          apiBlob(`/books/${bookId}/content${converted ? '?format=epub' : ''}`),
          user ? api<Progress | undefined>(`/progress/${bookId}`).catch(() => undefined) : Promise.resolve(undefined),
        ])
        if (cancelled) return
        const file = new File([blob], converted ? `${title}.epub` : fileName, { type: blob.type })
        const v = document.createElement('foliate-view') as FoliateView
        v.style.cssText = 'display:block;width:100%;height:100%'
        container.replaceChildren(v)
        view.current = v
        await v.open(file)
        if (cancelled) return
        const save = user && new ProgressSaver({
          base: progress?.updatedAt,
          send: async (json, closing) => {
            try {
              return { saved: true, current: await api<Progress>(`/progress/${bookId}`, { method: 'PUT', json, keepalive: closing }) }
            } catch (e) {
              if (!(e instanceof ApiError)) throw e
              if (e.status === 409) return { saved: false, current: e.body as Progress }
              throw Object.assign(e, { retry: e.status >= 500 })
            }
          },
          onConflict: setElsewhere,
        })
        saver.current = save
        const syncsWithKoreader = !converted && ['epub', 'kepub'].includes(format.toLowerCase())
        v.renderer.addEventListener('relocate', ((e: CustomEvent<Relocation>) => {
          const at = v.lastLocation
          if (!at) return
          const progress = at.fraction ?? 0
          setFraction(progress)
          setChapter(at.tocItem?.label ?? '')
          // 'anchor' is the same place in a new layout (window or font size).
          if (!save || restoring.current || e.detail.reason === 'anchor') return
          save.moved({
            location: at.cfi,
            progress,
            finished: progress > 0.995,
            koreaderPosition: syncsWithKoreader ? toKoreaderPosition(e.detail.index, e.detail.range) : undefined,
          })
        }) as EventListener)
        v.addEventListener('load', ((e: CustomEvent<{ doc: Document }>) => e.detail.doc.addEventListener('keydown', onKey)) as EventListener)
        setToc(v.book.toc ?? [])
        applyStyles()
        restoring.current = true
        await showPosition(v, progress)
        restoring.current = false
        setLoading(false)
      } catch (e) {
        if (!cancelled) {
          setError(e)
          setLoading(false)
        }
      }
    })()
    return () => {
      cancelled = true
      const closing = saver.current?.flush(true)
      saver.current = null
      setElsewhere(null)
      void closing?.then(() => qc.invalidateQueries({ queryKey: ['shelf'] }))
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [bookId, book.data?.book.fileName, config.data])

  useEffect(() => {
    applyStyles()
    localStorage.setItem('nopds.reader.font', String(fontSize))
  }, [applyStyles, fontSize])

  useEffect(() => {
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onKey])

  // The tab may never come back once hidden, and closing it does not unmount the page.
  useEffect(() => {
    const flush = () => void saver.current?.flush(true)
    const onVisibility = () => document.visibilityState === 'hidden' && flush()
    document.addEventListener('visibilitychange', onVisibility)
    window.addEventListener('pagehide', flush)
    return () => {
      document.removeEventListener('visibilitychange', onVisibility)
      window.removeEventListener('pagehide', flush)
    }
  }, [])

  const goElsewhere = async () => {
    const v = view.current
    if (!v || !elsewhere) return
    saver.current?.accept()
    setElsewhere(null)
    restoring.current = true
    await showPosition(v, elsewhere)
    restoring.current = false
  }

  const stayHere = () => {
    void saver.current?.keep()
    setElsewhere(null)
  }

  const size = (delta: number) => {
    const i = FONT_SIZES.indexOf(fontSize)
    setFontSize(FONT_SIZES[Math.min(FONT_SIZES.length - 1, Math.max(0, (i < 0 ? 1 : i) + delta))])
  }

  return (
    <div className="fixed inset-0 z-40 flex flex-col bg-bg">
      <header className="flex h-12 items-center gap-2 border-b border-line px-2">
        <Link to={`/book/${bookId}`} className="btn-ghost px-2" aria-label={t('common.back')}>
          <ArrowLeft className="h-5 w-5" />
        </Link>
        <div className="min-w-0 flex-1">
          <div className="truncate text-sm font-medium">{book.data?.book.title}</div>
          {chapter && <div className="truncate text-xs muted">{chapter}</div>}
        </div>
        <button className="btn-ghost px-2" onClick={() => size(-1)} aria-label={t('reader.smaller')}><Minus className="h-4 w-4" /></button>
        <span className="w-10 text-center text-xs tabular-nums muted">{fontSize}%</span>
        <button className="btn-ghost px-2" onClick={() => size(1)} aria-label={t('reader.larger')}><Plus className="h-4 w-4" /></button>
        {toc.length > 0 && (
          <button className="btn-ghost px-2" onClick={() => setTocOpen((v) => !v)} aria-label={t('reader.toc')} aria-expanded={tocOpen}>
            <List className="h-5 w-5" />
          </button>
        )}
      </header>
      <div className="relative flex min-h-0 flex-1">
        <button className="hidden w-12 items-center justify-center muted hover:text-accent sm:flex" onClick={() => view.current?.goLeft()} aria-label={t('common.prev')}>
          <ChevronLeft className="h-6 w-6" />
        </button>
        <div ref={host} className="min-w-0 flex-1" />
        <button className="hidden w-12 items-center justify-center muted hover:text-accent sm:flex" onClick={() => view.current?.goRight()} aria-label={t('common.next')}>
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
              <button className="btn-ghost" onClick={stayHere}>{t('reader.stayHere')}</button>
              <button className="btn-primary" onClick={goElsewhere}>{t('reader.goThere')}</button>
            </div>
          </div>
        )}
        {tocOpen && (
          <nav className="absolute inset-y-0 right-0 w-80 max-w-full overflow-y-auto border-l border-line bg-surface p-3 shadow-xl">
            <TocList items={toc} onPick={(href) => { view.current?.goTo(href); setTocOpen(false) }} />
          </nav>
        )}
      </div>
      <footer className="flex h-8 items-center gap-3 px-4 text-xs muted">
        <div className="h-1 flex-1 overflow-hidden rounded bg-accent-faint">
          <div className="h-full bg-accent transition-all" style={{ width: `${fraction * 100}%` }} />
        </div>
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
