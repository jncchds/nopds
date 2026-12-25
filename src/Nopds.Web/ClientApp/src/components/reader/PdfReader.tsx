import { useCallback, useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Contrast, Minus, Plus } from 'lucide-react'
import clsx from 'clsx'
// The viewer finds the library in a global that the first import sets.
import * as pdfjs from 'pdfjs-dist'
import { EventBus, LinkTarget, PDFLinkService, PDFViewer } from 'pdfjs-dist/web/pdf_viewer.mjs'
import workerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url'
import 'pdfjs-dist/web/pdf_viewer.css'
import './PdfReader.css'
import { apiFetch } from '../../api/client'
import type { BookSummary, Progress } from '../../api/types'
import { useReaderProgress } from '../../hooks/useReaderProgress'
import { pdfPage, pdfPosition, swipeTurn } from '../../lib/pdfPosition'
import { CHUNK, RangeLoader } from '../../lib/rangeLoader'
import { pageTurn } from '../../lib/readerKeys'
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
        v.setDocument(doc)
        linkService.setDocument(doc)

        const outline = await doc.getOutline().catch(() => undefined)
        if (signal.aborted) return
        targets.current = []
        setToc(contents(outline, targets.current))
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
    }
    // The language only matters for labels; changing it must not reopen the book.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [book.id, book.fileSize, load, start, stop])

  const turn = useCallback((direction: 'left' | 'right') => {
    touched.current = true
    if (direction === 'left') viewer.current?.previousPage()
    else viewer.current?.nextPage()
  }, [])

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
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
  }, [turn])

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

  const colors = () => {
    localStorage.setItem(COLORS_KEY, adapt ? 'original' : 'dark')
    setAdapt(!adapt)
  }

  return (
    <ReaderFrame
      bookId={book.id}
      title={book.title}
      tools={
        <>
          <button className="btn-ghost hidden px-2 dark:inline-flex" onClick={colors} aria-label={t('reader.darkPages')} title={t('reader.darkPages')} aria-pressed={adapt}>
            <Contrast className={clsx('h-4 w-4', adapt && 'text-accent')} />
          </button>
          <button className="btn-ghost px-2" onClick={() => zoom(1 / ZOOM.step)} aria-label={t('reader.zoomOut')}><Minus className="h-4 w-4" /></button>
          <button
            className={clsx('w-10 rounded text-center text-xs tabular-nums hover:text-accent', fit ? 'text-accent' : 'muted')}
            onClick={fitWidth} aria-label={`${t('reader.fitWidth')}, ${Math.round(scale * 100)}%`} title={t('reader.fitWidth')} aria-pressed={fit}
          >
            {Math.round(scale * 100)}%
          </button>
          <button className="btn-ghost px-2" onClick={() => zoom(ZOOM.step)} aria-label={t('reader.zoomIn')}><Plus className="h-4 w-4" /></button>
        </>
      }
      toc={toc}
      onPick={(href) => {
        touched.current = true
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
        <div ref={container} tabIndex={0} aria-label={book.title} role="document" className={clsx('pdf-reader absolute inset-0 overflow-auto outline-none', adapt && 'pdf-adapt', wide && 'pdf-wide')}>
          <div className="pdfViewer" />
        </div>
      </div>
    </ReaderFrame>
  )
}
