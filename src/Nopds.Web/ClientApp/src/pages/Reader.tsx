import { lazy, Suspense, useCallback, useEffect, useRef, useState } from 'react'
import { Link, useParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import { Minus, Plus } from 'lucide-react'
import { apiBlob } from '../api/client'
import { useBook, useConfig } from '../api/hooks'
import type { BookSummary, Progress } from '../api/types'
import { ReaderFrame, type TocItem } from '../components/reader/ReaderFrame'
import { ErrorBox, Loading } from '../components/ui'
import { useReaderProgress } from '../hooks/useReaderProgress'
import { readerSource } from '../lib/format'
import { parseKoreaderPosition, resolveKoreaderPosition, toKoreaderPosition } from '../lib/koreaderPosition'
import { pageTurn } from '../lib/readerKeys'

// Not kept offline with the rest of the app, so it may be missing without a connection or right after an update.
const PdfReader = lazy(() => import('../components/reader/PdfReader').catch(() => ({ default: PdfReaderMissing })))

function PdfReaderMissing({ book }: { book: BookSummary }) {
  const { t } = useTranslation()
  return (
    <div className="mx-auto max-w-lg space-y-4 p-6">
      <ErrorBox error={new Error(t('reader.unavailable'))} />
      <div className="flex gap-2">
        <button className="btn-primary" onClick={() => location.reload()}>{t('reader.tryAgain')}</button>
        <Link className="btn-ghost" to={`/book/${book.id}`}>{t('common.back')}</Link>
      </div>
    </div>
  )
}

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

/** In-browser reader. Position is saved per user and shared with KOReader (EPUB, PDF). */
export default function Reader() {
  const { id } = useParams()
  const book = useBook(Number(id))
  const config = useConfig()
  if (book.error || config.error) return <ErrorBox error={book.error ?? config.error} />
  if (!book.data || !config.data) return <Loading />
  const summary = book.data.book
  return summary.format.toLowerCase() === 'pdf'
    ? <Suspense fallback={<Loading />}><PdfReader key={summary.id} book={summary} /></Suspense>
    : <FoliateReader key={summary.id} book={summary} conversions={config.data.readerConversions} />
}

/** foliate-js: EPUB, FB2, MOBI/AZW3 and CBZ natively; DOCX, ODT, RTF, TXT, ... through the server's EPUB conversion. */
function FoliateReader({ book, conversions }: { book: BookSummary; conversions: readonly string[] }) {
  const { id: bookId, fileName, format, title } = book
  const converted = readerSource(format, conversions) === 'epub'
  const { t } = useTranslation()
  const { load, start, stop, accept, keep, elsewhere } = useReaderProgress(bookId)
  const host = useRef<HTMLDivElement>(null)
  const view = useRef<FoliateView | null>(null)
  const [error, setError] = useState<unknown>(null)
  const [loading, setLoading] = useState(true)
  const [fraction, setFraction] = useState(0)
  const [toc, setToc] = useState<TocItem[]>([])
  const [chapter, setChapter] = useState('')
  const [fontSize, setFontSize] = useState(() => Number(localStorage.getItem('nopds.reader.font') ?? 100))
  /** The app itself is moving the book to a saved position; such moves are not saved. */
  const restoring = useRef(false)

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
    if (!container) return
    ;(async () => {
      try {
        await import('foliate-js/view.js')
        const [blob, progress] = await Promise.all([
          apiBlob(`/books/${bookId}/content${converted ? '?format=epub' : ''}`),
          load(),
        ])
        if (cancelled) return
        const file = new File([blob], converted ? `${title}.epub` : fileName, { type: blob.type })
        const v = document.createElement('foliate-view') as FoliateView
        v.style.cssText = 'display:block;width:100%;height:100%'
        container.replaceChildren(v)
        view.current = v
        await v.open(file)
        if (cancelled) return
        const moved = start(progress)
        const syncsWithKoreader = !converted && ['epub', 'kepub'].includes(format.toLowerCase())
        v.renderer.addEventListener('relocate', ((e: CustomEvent<Relocation>) => {
          const at = v.lastLocation
          if (!at) return
          const progress = at.fraction ?? 0
          setFraction(progress)
          setChapter(at.tocItem?.label ?? '')
          // 'anchor' is the same place in a new layout (window or font size).
          if (restoring.current || e.detail.reason === 'anchor') return
          moved({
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
      stop()
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [bookId, fileName, converted, load, start, stop])

  useEffect(() => {
    applyStyles()
    localStorage.setItem('nopds.reader.font', String(fontSize))
  }, [applyStyles, fontSize])

  useEffect(() => {
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onKey])

  const goElsewhere = async () => {
    const v = view.current
    if (!v || !elsewhere) return
    accept()
    restoring.current = true
    await showPosition(v, elsewhere)
    restoring.current = false
  }

  const size = (delta: number) => {
    const i = FONT_SIZES.indexOf(fontSize)
    setFontSize(FONT_SIZES[Math.min(FONT_SIZES.length - 1, Math.max(0, (i < 0 ? 1 : i) + delta))])
  }

  return (
    <ReaderFrame
      bookId={book.id}
      title={book.title}
      subtitle={chapter}
      tools={
        <>
          <button className="btn-ghost px-2" onClick={() => size(-1)} aria-label={t('reader.smaller')}><Minus className="h-4 w-4" /></button>
          <span className="w-10 text-center text-xs tabular-nums muted">{fontSize}%</span>
          <button className="btn-ghost px-2" onClick={() => size(1)} aria-label={t('reader.larger')}><Plus className="h-4 w-4" /></button>
        </>
      }
      toc={toc}
      onPick={(href) => void view.current?.goTo(href)}
      onTurn={(turn) => void (turn === 'left' ? view.current?.goLeft() : view.current?.goRight())}
      fraction={fraction}
      loading={loading}
      error={error}
      elsewhere={elsewhere}
      onGoThere={goElsewhere}
      onStayHere={keep}
    >
      <div ref={host} className="min-w-0 flex-1" />
    </ReaderFrame>
  )
}
