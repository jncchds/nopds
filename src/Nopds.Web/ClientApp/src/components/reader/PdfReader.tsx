import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import clsx from 'clsx'
// The viewer finds the library in a global that the first import sets.
import * as pdfjs from 'pdfjs-dist'
import { EventBus, LinkTarget, PDFLinkService, PDFViewer } from 'pdfjs-dist/web/pdf_viewer.mjs'
import workerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url'
import 'pdfjs-dist/web/pdf_viewer.css'
import './PdfReader.css'
import { apiFetch } from '../../api/client'
import type { BookMark, BookSummary, Progress } from '../../api/types'
import { useBookSearch } from '../../hooks/useBookSearch'
import { useMarks } from '../../hooks/useMarks'
import { useReaderCommands, useReaderPanels } from '../../hooks/useReaderPanels'
import { useReaderProgress } from '../../hooks/useReaderProgress'
import { useReaderSettings } from '../../hooks/useReaderSettings'
import { findText, searchBook, type SearchHit, type SearchState } from '../../lib/bookSearch'
import { pdfPage, pdfPosition, swipeTurn } from '../../lib/pdfPosition'
import { CHUNK, RangeLoader } from '../../lib/rangeLoader'
import { pageTurn } from '../../lib/readerKeys'
import { rangeOf, textMap } from '../../lib/textMap'
import { Choice, Row, Stepper, ThemeChoice } from './AppearancePanel'
import { MarksPanel } from './MarksPanel'
import { ReaderFrame, type TocItem } from './ReaderFrame'

pdfjs.GlobalWorkerOptions.workerSrc = workerUrl

/** Files up to this size load whole, which also keeps them for reading offline. */
const WHOLE_FILE = 5 * 1024 * 1024
const ASSETS = `/pdfjs/${pdfjs.version}/`
const FIT = 'page-width'
const ZOOM = { min: 0.25, max: 5, step: 1.2 }
const COLORS_KEY = 'nopds.reader.pdfColors'

/** Our own labels are set on the pages below; the viewer would only add English ones. */
const NO_L10N = {
  getLanguage: () => 'en-us',
  getDirection: () => 'ltr',
  get: async () => '',
  translate: async () => {},
  translateOnce: async () => {},
  destroy: async () => {},
  pause: () => {},
  resume: () => {},
}

class Transport extends pdfjs.PDFDataRangeTransport {
  private readonly loader: RangeLoader
  private readonly onError: (e: unknown) => void

  constructor(loader: RangeLoader, length: number, first: Uint8Array, onError: (e: unknown) => void) {
    super(length, first)
    this.loader = loader
    this.onError = onError
  }

  requestDataRange(begin: number, end: number) {
    this.loader.read(begin, end).then(
      (data) => this.onDataRange(begin, data),
      (e) => !this.loader.aborted && this.onError(e),
    )
  }

  abort() {
    this.loader.close()
  }
}

type Outline = Awaited<ReturnType<pdfjs.PDFDocumentProxy['getOutline']>>
type Destination = string | unknown[]

/** A match: the page, and which of its matches. */
interface PageMatch { page: number; nth: number }
const FOUND = 'nopds-found'
const NOTHING_MISSING: ReadonlySet<number> = new Set()

/** The page each contents entry leads to, in the order of the contents. Broken entries are left out. */
async function contentsPages(doc: pdfjs.PDFDocumentProxy, toc: TocItem[], targets: Destination[]): Promise<{ item: TocItem; page: number }[]> {
  const pages: { item: TocItem; page: number }[] = []
  const flat = (items: TocItem[]): TocItem[] => items.flatMap((item) => [item, ...flat(item.subitems ?? [])])
  for (const item of flat(toc).slice(0, 2000)) {
    try {
      const target = targets[Number(item.href)]
      const [ref] = (typeof target === 'string' ? await doc.getDestination(target) : target) ?? []
      const page = typeof ref === 'number' ? ref + 1 : ref ? (await doc.getPageIndex(ref as never)) + 1 : 0
      if (page) pages.push({ item, page })
    } catch {
      // Leads nowhere.
    }
  }
  return pages
}

const entryAt = (entries: { item: TocItem; page: number }[], page: number) =>
  entries.reduce<TocItem | undefined>((last, entry) => (entry.page <= page ? entry.item : last), undefined)

/** The outline as contents; `href` is the index of the destination in `targets`. */
function contents(outline: Outline | undefined, targets: Destination[]): TocItem[] {
  return (outline ?? []).flatMap((item) => {
    const subitems = contents(item.items, targets)
    if (!item.dest) return subitems
    return [{ label: item.title, href: String(targets.push(item.dest) - 1), subitems }]
  })
}

/** Reads PDFs with pdf.js: pages one below the other, only those near the current one drawn. */
export default function PdfReader({ book }: { book: BookSummary }) {
  const { t } = useTranslation()
  const { load, start, stop, accept, keep, elsewhere } = useReaderProgress(book.id)
  const { settings, change, theme } = useReaderSettings()
  const { enabled: canMark, marks, add, remove } = useMarks(book.id)
  const container = useRef<HTMLDivElement>(null)
  const viewer = useRef<PDFViewer | null>(null)
  const links = useRef<PDFLinkService | null>(null)
  const targets = useRef<Destination[]>([])
  /** Pages change only because the user does something; before that it is the layout settling. */
  const touched = useRef(false)
  const [error, setError] = useState<unknown>(null)
  const [loading, setLoading] = useState(true)
  const [pages, setPages] = useState(0)
  const [page, setPage] = useState(1)
  const [toc, setToc] = useState<TocItem[]>([])
  const [scale, setScale] = useState(1)
  const [fit, setFit] = useState(true)
  const [wide, setWide] = useState(false)
  const [adapt, setAdapt] = useState(() => localStorage.getItem(COLORS_KEY) !== 'original')
  const [entries, setEntries] = useState<{ item: TocItem; page: number }[]>([])
  const [notice, setNotice] = useState('')
  const panels = useReaderPanels(useCallback(() => container.current?.focus({ preventScroll: true }), []))

  useEffect(() => {
    const element = container.current
    if (!element) return
    const closed = new AbortController()
    const { signal } = closed
    let task: pdfjs.PDFDocumentLoadingTask | undefined
    const fail = (e: unknown) => {
      if (signal.aborted) return
      setError(e instanceof Error && e.name === 'PasswordException' ? new Error(t('reader.password')) : e)
      setLoading(false)
    }
    const path = `/books/${book.id}/content`
    const loader = new RangeLoader((from, to, s) =>
      apiFetch(path, { signal: s, headers: book.fileSize > WHOLE_FILE ? { Range: `bytes=${from}-${to}` } : {} }))
    touched.current = false

    ;(async () => {
      try {
        const [{ length, first }, progress] = await Promise.all([loader.open(), load()])
        if (signal.aborted) return
        task = pdfjs.getDocument({
          ...(first.length < length ? { range: new Transport(loader, length, first, fail) } : { data: first }),
          rangeChunkSize: CHUNK,
          disableAutoFetch: true,
          disableStream: true,
          enableXfa: false,
          cMapUrl: `${ASSETS}cmaps/`,
          standardFontDataUrl: `${ASSETS}standard_fonts/`,
          wasmUrl: `${ASSETS}wasm/`,
          iccUrl: `${ASSETS}iccs/`,
        })
        const doc = await task.promise
        if (signal.aborted) return

        const eventBus = new EventBus()
        const linkService = new PDFLinkService({
          eventBus, externalLinkTarget: LinkTarget.BLANK, externalLinkRel: 'noopener noreferrer nofollow', ignoreDestinationZoom: true,
        })
        // No scripting manager: scripts in the document never run. Forms are shown, not filled in.
        const v = new PDFViewer({
          container: element, eventBus, linkService, abortSignal: signal, l10n: NO_L10N, removePageBorders: true,
          annotationMode: pdfjs.AnnotationMode.ENABLE, annotationEditorMode: pdfjs.AnnotationEditorType.DISABLE,
          imageResourcesPath: `${ASSETS}images/`,
        } as unknown as ConstructorParameters<typeof PDFViewer>[0])
        linkService.setViewer(v)
        viewer.current = v
        links.current = linkService

        const at = pdfPage(progress, doc.numPages)
        const moved = start(progress)
        let last = at
        eventBus.on('pagesinit', () => {
          v.currentScaleValue = FIT
          v.currentPageNumber = at
          setPage(at)
          setPages(doc.numPages)
          setLoading(false)
          element.focus({ preventScroll: true })
        })
        eventBus.on('pagechanging', ({ pageNumber }: { pageNumber: number }) => {
          setPage(pageNumber)
          if (touched.current && pageNumber !== last) moved(pdfPosition(pageNumber, doc.numPages))
          last = pageNumber
        })
        eventBus.on('scalechanging', ({ scale: s }: { scale: number }) => {
          setScale(s)
          requestAnimationFrame(() => setWide(element.scrollWidth > element.clientWidth + 1))
        })
        eventBus.on('pagerendered', ({ source, pageNumber }: { source: { div: HTMLElement }; pageNumber: number }) =>
          source.div.setAttribute('aria-label', t('reader.page', { page: pageNumber })))
        let drawnFor: unknown
        eventBus.on('textlayerrendered', ({ pageNumber }: { pageNumber: number }) => {
          const wanted = showing.current
          if (pageNumber !== wanted?.hit.page) return
          // Only the first time: later the page is drawn again because the user zooms or scrolls.
          onText.current(drawnFor !== wanted)
          drawnFor = wanted
        })
        v.setDocument(doc)
        linkService.setDocument(doc)

        const outline = await doc.getOutline().catch(() => undefined)
        if (signal.aborted) return
        targets.current = []
        const list = contents(outline, targets.current)
        setToc(list)
        const known = await contentsPages(doc, list, targets.current)
        if (!signal.aborted) setEntries(known)
      } catch (e) {
        fail(e)
      }
    })()

    const onResize = new ResizeObserver(() => {
      const v = viewer.current
      if (!v?.pdfDocument) return
      if (v.currentScaleValue === FIT) v.currentScaleValue = FIT
      v.update()
      setWide(element.scrollWidth > element.clientWidth + 1)
    })
    onResize.observe(element)

    return () => {
      closed.abort()
      onResize.disconnect()
      stop()
      loader.close()
      viewer.current?.setDocument(null as never)
      viewer.current = null
      links.current = null
      void task?.destroy()
      element.firstElementChild?.replaceChildren()
      setLoading(true)
      setError(null)
      setToc([])
      setEntries([])
    }
    // The language only matters for labels; changing it must not reopen the book.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [book.id, book.fileSize, load, start, stop])

  const turn = useCallback((direction: 'left' | 'right') => {
    touched.current = true
    if (direction === 'left') viewer.current?.previousPage()
    else viewer.current?.nextPage()
  }, [])

  // ------------------------------------------------------------------ search

  const find = useCallback(async (query: string, signal: AbortSignal, onChange: (state: SearchState<PageMatch>) => void) => {
    const doc = viewer.current?.pdfDocument as pdfjs.PDFDocumentProxy | undefined
    if (!doc) return
    const nths = new Map<number, number>()
    await searchBook<PageMatch>({
      query, signal, onChange, sections: doc.numPages,
      read: async (index) => {
        const p = await doc.getPage(index + 1)
        const { items } = await p.getTextContent()
        return { raw: items.map((item) => ('str' in item ? item.str + (item.hasEOL ? '\n' : '') : '')).join('') }
      },
      locate: (index) => {
        const nth = nths.get(index) ?? 0
        nths.set(index, nth + 1)
        return { place: { page: index + 1, nth } }
      },
    })
  }, [])

  const showing = useRef<{ hit: PageMatch; query: string } | null>(null)
  /** Marks the current match on its page, once the page has its text, and brings it into view. */
  const drawMatch = useCallback((scroll: boolean) => {
    const element = container.current
    const wanted = showing.current
    // Browsers without this kind of highlight still show the page.
    const highlights = typeof Highlight === 'undefined' ? undefined : CSS.highlights
    highlights?.delete(FOUND)
    if (!element || !wanted) return
    const layer = element.querySelector(`.page[data-page-number="${wanted.hit.page}"] .textLayer`)
    if (!layer?.firstChild) return
    const map = textMap(layer)
    const match = findText(map.raw, wanted.query, wanted.hit.nth + 1)[wanted.hit.nth]
    if (!match) return
    const range = rangeOf(map, match.start, match.end)
    highlights?.set(FOUND, new Highlight(range))
    if (!scroll) return
    const rect = range.getBoundingClientRect()
    const box = element.getBoundingClientRect()
    if (rect.top < box.top + 20 || rect.bottom > box.bottom - 60) element.scrollTop += rect.top - box.top - box.height / 3
    if (rect.left < box.left || rect.right > box.right) element.scrollLeft += rect.left - box.left - 40
    const side = document.querySelector('[data-side-panel]')?.getBoundingClientRect()
    if (side && range.getBoundingClientRect().right > side.left) panels.close()
  }, [panels])

  const search = useBookSearch(find, (hit: SearchHit<PageMatch> | undefined) => {
    showing.current = hit ? { hit: hit.place, query: search.state?.query ?? '' } : null
    if (hit && viewer.current) {
      touched.current = true
      if (viewer.current.currentPageNumber !== hit.place.page) viewer.current.currentPageNumber = hit.place.page
    }
    drawMatch(true)
  })
  const onText = useRef(drawMatch)
  useEffect(() => { onText.current = drawMatch }, [drawMatch])

  // ------------------------------------------------------------------ bookmarks

  const pageOf = (mark: BookMark) => pdfPage({ location: mark.location, progress: mark.progress }, pages)
  const here = marks.filter((m) => pageOf(m) === page)
  const toggleBookmark = async () => {
    try {
      if (here.length) await Promise.all(here.map((m) => remove(m.id)))
      else await add({ kind: 'bookmark', location: String(page), progress: page / pages, chapter: entryAt(entries, page)?.label.trim().slice(0, 300) })
    } catch {
      setNotice(t('reader.notSaved'))
    }
  }
  const onBookmark = canMark && pages ? () => void toggleBookmark() : undefined

  const command = useReaderCommands({ panels, search, onBookmark, hasContents: toc.length > 0, hasMarks: canMark, hasSearch: true })

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (command(e)) return
      const direction = pageTurn(e)
      const element = container.current
      if (!element) return
      touched.current = true
      if (!direction) return
      e.preventDefault()
      // A page is usually higher than the window: these keys go on by a screen, the arrows by a page.
      if (e.key.startsWith('Arrow')) turn(direction)
      else element.scrollBy({ top: element.clientHeight * (direction === 'left' ? -0.9 : 0.9) })
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [turn, command])

  useEffect(() => {
    const element = container.current
    if (!element) return
    const onTouch = () => { touched.current = true }
    let from: { x: number; y: number; time: number } | undefined
    const point = (touch: Touch, e: TouchEvent) => ({ x: touch.clientX, y: touch.clientY, time: e.timeStamp })
    const onStart = (e: TouchEvent) => {
      onTouch()
      const free = e.touches.length === 1 && element.scrollWidth <= element.clientWidth + 1 && (window.visualViewport?.scale ?? 1) < 1.05
      from = free ? point(e.touches[0], e) : undefined
    }
    const onEnd = (e: TouchEvent) => {
      const direction = from && window.getSelection()?.isCollapsed !== false && swipeTurn(from, point(e.changedTouches[0], e))
      from = undefined
      if (direction) turn(direction)
    }
    const passive = { passive: true }
    element.addEventListener('wheel', onTouch, passive)
    element.addEventListener('pointerdown', onTouch, passive)
    element.addEventListener('touchstart', onStart, passive)
    element.addEventListener('touchend', onEnd, passive)
    return () => {
      element.removeEventListener('wheel', onTouch)
      element.removeEventListener('pointerdown', onTouch)
      element.removeEventListener('touchstart', onStart)
      element.removeEventListener('touchend', onEnd)
    }
  }, [turn])

  const zoom = (factor: number) => {
    const v = viewer.current
    if (!v?.pdfDocument) return
    setFit(false)
    v.currentScale = Math.min(ZOOM.max, Math.max(ZOOM.min, v.currentScale * factor))
  }

  const fitWidth = () => {
    if (!viewer.current?.pdfDocument) return
    setFit(true)
    viewer.current.currentScaleValue = FIT
  }

  const goThere = (to: Progress) => {
    accept()
    if (!viewer.current) return
    touched.current = false
    viewer.current.currentPageNumber = pdfPage(to, pages)
  }

  const colors = (value: 'match' | 'original') => {
    localStorage.setItem(COLORS_KEY, value === 'match' ? 'dark' : 'original')
    setAdapt(value === 'match')
  }

  const entry = useMemo(() => entryAt(entries, page), [entries, page])
  const percent = `${Math.round(scale * 100)}%`
  const go = (to: number) => {
    touched.current = true
    if (viewer.current) viewer.current.currentPageNumber = to
    if (document.querySelector('[data-side-panel]')) panels.close()
  }

  return (
    <ReaderFrame
      bookId={book.id}
      title={book.title}
      subtitle={entry?.label}
      theme={theme}
      panels={panels}
      appearance={
        <>
          <ThemeChoice value={settings.theme} onChange={(value) => change({ ...settings, theme: value })} />
          <Row label={t('reader.zoom')}>
            <Stepper value={percent} less={t('reader.zoomOut')} more={t('reader.zoomIn')} onLess={() => zoom(1 / ZOOM.step)} onMore={() => zoom(ZOOM.step)} />
          </Row>
          <Row>
            <button className={clsx('flex-1 rounded-md border border-line px-1 py-1.5 text-[13px]', fit ? 'bg-accent-faint font-semibold text-accent' : 'bg-input muted hover:text-fg')} onClick={fitWidth} aria-pressed={fit}>
              {t('reader.fitWidth')}
            </button>
          </Row>
          {theme !== 'light' && (
            <Row label={t('reader.colors')}>
              <Choice value={adapt ? 'match' : 'original'} onChange={colors} options={[['match', t('reader.colorsMatch')], ['original', t('reader.colorsOriginal')]]} />
            </Row>
          )}
        </>
      }
      marks={canMark && (
        <MarksPanel
          marks={marks} missing={NOTHING_MISSING} onPick={(mark) => go(pageOf(mark))} onEdit={async () => {}} onExport={() => {}}
          onDelete={(mark) => void remove(mark.id).catch(() => setNotice(t('reader.notSaved')))}
          place={(mark) => [t('reader.page', { page: pageOf(mark) }), mark.chapter].filter(Boolean).join(' · ')}
        />
      )}
      search={pages ? (search as never) : undefined}
      bookmarked={here.length > 0}
      onBookmark={onBookmark}
      notice={notice}
      onNoticeClose={() => setNotice('')}
      tocHref={entry?.href}
      toc={toc}
      onPick={(href) => {
        touched.current = true
        panels.close()
        void links.current?.goToDestination(targets.current[Number(href)] as never)
      }}
      onTurn={turn}
      fraction={pages ? page / pages : 0}
      position={pages ? `${page} / ${pages}` : undefined}
      loading={loading}
      error={error}
      elsewhere={elsewhere}
      onGoThere={() => elsewhere && goThere(elsewhere)}
      onStayHere={keep}
    >
      <div className="relative min-w-0 flex-1">
        <div ref={container} tabIndex={0} aria-label={book.title} role="document" className={clsx('pdf-reader absolute inset-0 overflow-auto outline-none', adapt && `pdf-adapt-${theme}`, wide && 'pdf-wide')}>
          <div className="pdfViewer" />
        </div>
      </div>
    </ReaderFrame>
  )
}
