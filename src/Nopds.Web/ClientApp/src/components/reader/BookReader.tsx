import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { apiBlob, ApiError } from '../../api/client'
import type { BookMark, BookSummary, MarkColor, NewMark } from '../../api/types'
import { useBookSearch } from '../../hooks/useBookSearch'
import { useMarks } from '../../hooks/useMarks'
import { useReaderCommands, useReaderPanels } from '../../hooks/useReaderPanels'
import { useReaderProgress } from '../../hooks/useReaderProgress'
import { useReaderSettings } from '../../hooks/useReaderSettings'
import { searchBook, type SearchHit, type SearchState } from '../../lib/bookSearch'
import {
  chapterOf, describe, inBook, keepCentered, pageStart, placeMarks, progressAt, rangeIn, screenRect, showPosition, startsOn, tidy,
  type FoliateView, type Placed, type Relocation,
} from '../../lib/foliateBook'
import { bookFont } from '../../lib/bookFonts'
import { displayName, formatDate, readerSource } from '../../lib/format'
import { toKoreaderPosition } from '../../lib/koreaderPosition'
import { cut, MAX_QUOTE } from '../../lib/markAnchor'
import { marksToMarkdown } from '../../lib/marksMarkdown'
import { saveMarkdown } from '../../lib/exportMarks'
import { pageTurn } from '../../lib/readerKeys'
import { bookLayout, bookStyles, type ReaderSettings, type ShownTheme } from '../../lib/readerSettings'
import { rangeOf, type TextMap } from '../../lib/textMap'
import { BookAppearance, ThemeChoice } from './AppearancePanel'
import { MARK_COLORS } from './markColors'
import { MarksPanel } from './MarksPanel'
import { NoteEditor } from './NoteEditor'
import { ReaderFrame, type TocItem } from './ReaderFrame'
import { NearText, SelectionMenu } from './SelectionMenu'

const FOUND = 'found'
const FOUND_COLOR: Record<ShownTheme, string> = { light: '#8f4f17', sepia: '#874510', dark: '#d19a4f' }
/** Sections of this size take a noticeable time to lay out. */
const BIG_SECTION = 200_000

interface Place { index: number; range?: Range | null; cfi: string; progress: number; chapter?: string }

type Menu =
  | { kind: 'selection'; index: number; range: Range; rect: DOMRect }
  | { kind: 'note'; rect: DOMRect; mark: BookMark | NewMark }

type HighlightModule = typeof import('foliate-js/overlayer.js')

/** foliate-js: EPUB, FB2, MOBI/AZW3 and CBZ natively; DOCX, ODT, RTF, TXT, ... through the server's EPUB conversion. */
export function BookReader({ book, conversions }: { book: BookSummary; conversions: readonly string[] }) {
  const { id: bookId, fileName, format, title } = book
  const converted = readerSource(format, conversions) === 'epub'
  const { t, i18n } = useTranslation()
  const { load, start, stop, accept, keep, elsewhere } = useReaderProgress(bookId)
  const { settings, change, theme } = useReaderSettings()
  const { enabled: canMark, marks, add, edit, remove } = useMarks(bookId)
  const host = useRef<HTMLDivElement>(null)
  const view = useRef<FoliateView | null>(null)
  const overlay = useRef<HighlightModule['Overlayer'] | null>(null)
  const [error, setError] = useState<unknown>(null)
  const [loading, setLoading] = useState(true)
  const [busy, setBusy] = useState(false)
  const [notice, setNotice] = useState('')
  const [flows, setFlows] = useState(false)
  const [hasText, setHasText] = useState(false)
  const [toc, setToc] = useState<TocItem[]>([])
  const [tocItem, setTocItem] = useState<TocItem | null>(null)
  const [place, setPlace] = useState<Place | null>(null)
  const [placed, setPlaced] = useState<ReadonlyMap<number, Placed | null>>(new Map())
  const [menu, setMenu] = useState<Menu | null>(null)
  /** The app itself is moving the book to a saved position; such moves are not saved. */
  const restoring = useRef(false)
  /** The user has scrolled since the layout last changed: a new layout scrolls too, and that is not reading. */
  const scrolling = useRef(false)
  const found = useRef<Placed | null>(null)

  const focusBook = useCallback(() => view.current?.renderer?.focusView?.(), [])
  const panels = useReaderPanels(focusBook)

  // ------------------------------------------------------------------ appearance

  const look = useRef({ settings, theme })
  const fonts = useRef('')
  const applyLook = useCallback((previous?: { settings: ReaderSettings; theme: ShownTheme }) => {
    const v = view.current
    if (!v?.renderer) return
    const { settings: now, theme: shown } = look.current
    scrolling.current = false
    if (now.align !== 'book') for (const { doc } of v.renderer.getContents()) if (doc) keepCentered(doc)
    v.renderer.setStyles?.(bookStyles(now, shown, fonts.current))
    if (v.isFixedLayout) return
    // Each of these lays the page out again, which takes long in a big chapter.
    const before = previous && bookLayout(previous.settings)
    for (const [name, value] of Object.entries(bookLayout(now))) if (before?.[name] !== value) v.renderer.setAttribute(name, value)
  }, [])
  useEffect(() => {
    const previous = look.current
    look.current = { settings, theme }
    if (previous.settings !== settings || previous.theme !== theme) applyLook(previous)
  }, [settings, theme, applyLook])

  const { font } = settings
  useEffect(() => {
    if (font === 'book') return
    let changed = false
    // Without the files the book is shown in a similar font of the system.
    bookFont(font).catch(() => '').then((css) => {
      if (changed || css === fonts.current) return
      fonts.current = css
      applyLook(look.current)
    })
    return () => { changed = true }
  }, [font, applyLook])

  // ------------------------------------------------------------------ marks and matches on the page

  const drawn = useRef({ marks, placed, theme })
  const draw = useCallback(() => {
    const v = view.current
    const { highlight, outline } = overlay.current ?? {}
    if (!v?.renderer || v.isFixedLayout || !highlight || !outline) return
    const { marks: all, placed: places, theme: shown } = drawn.current
    for (const { index, doc, overlayer } of v.renderer.getContents()) {
      if (!doc || !overlayer) continue
      const wanted = new Set<string>()
      const put = (key: string, cfi: string, how: typeof highlight, color: string) => {
        const range = rangeIn(v, doc, cfi)
        if (!range || range.collapsed) return
        wanted.add(key)
        overlayer.add(key, range, how, { color })
      }
      for (const mark of all) {
        const at = places.get(mark.id)
        if (mark.kind === 'highlight' && at?.index === index) put(String(mark.id), at!.cfi, highlight, MARK_COLORS[mark.color])
      }
      if (found.current?.index === index) put(FOUND, found.current!.cfi, outline, FOUND_COLOR[shown])
      for (const key of keysOf(overlayer)) if (!wanted.has(key)) overlayer.remove(key)
      drawnKeys.set(overlayer, wanted)
    }
  }, [])
  useEffect(() => {
    drawn.current = { marks, placed, theme }
    draw()
  }, [marks, placed, theme, draw])

  // Finds the places of new marks; those the reader just made come with their place.
  useEffect(() => {
    const v = view.current
    if (loading || !v) return
    const open = marks.filter((m) => !placed.has(m.id))
    if (!open.length) return
    const closed = new AbortController()
    void placeMarks(v, open, closed.signal).then((result) => {
      if (!closed.signal.aborted) setPlaced((known) => new Map([...known, ...result]))
    })
    return () => closed.abort()
  }, [marks, placed, loading])

  // ------------------------------------------------------------------ the book

  /** Moves the book because the user asked for it. */
  const go = useCallback(async (index: number | undefined, move: (v: FoliateView) => Promise<unknown>) => {
    const v = view.current
    if (!v) return
    const current = v.renderer.getContents()[0]?.index
    const slow = index !== undefined && index !== current && (v.book.sections[index]?.size ?? 0) > BIG_SECTION
    if (slow) {
      setBusy(true)
      // The page freezes while the section is laid out, so this has to be on the screen before.
      await new Promise((resolve) => requestAnimationFrame(() => setTimeout(resolve)))
    }
    try {
      await move(v)
    } finally {
      if (slow) setBusy(false)
    }
  }, [])

  const turn = useCallback((direction: 'left' | 'right') => {
    const v = view.current
    if (!v?.renderer) return
    scrolling.current = true
    const forward = (direction === 'right') !== (v.book.dir === 'rtl')
    // Scrolling by a screen keeps a few lines in view.
    const distance = v.renderer.scrolled ? v.renderer.size * 0.9 : undefined
    void (forward ? v.next(distance) : v.prev(distance))
  }, [])

  const readSelection = useCallback((doc: Document, index: number) => {
    const selection = doc.getSelection()
    const range = selection?.rangeCount && !selection.isCollapsed ? selection.getRangeAt(0).cloneRange() : undefined
    if (range && range.toString().trim()) setMenu((m) => (m?.kind === 'note' ? m : { kind: 'selection', index, range, rect: screenRect(range) }))
    else setMenu((m) => (m?.kind === 'selection' ? null : m))
  }, [])

  // Used by listeners inside the book, which stay from one render to the next.
  const handlers = useRef<{ onKey: (e: KeyboardEvent) => void; onMark: (id: number, rect: DOMRect) => void; closePopover: () => void }>(null!)

  useEffect(() => {
    let cancelled = false
    const container = host.current
    if (!container) return
    const cleanup: (() => void)[] = []
    ;(async () => {
      try {
        const [, { Overlayer }, blob, progress] = await Promise.all([
          import('foliate-js/view.js'),
          import('foliate-js/overlayer.js'),
          apiBlob(`/books/${bookId}/content${converted ? '?format=epub' : ''}`),
          load(),
        ])
        if (cancelled) return
        overlay.current = Overlayer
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
          const { reason, index, range } = e.detail
          const progress = progressAt(v, index)
          setPlace({ index, range, cfi: at.cfi, progress, chapter: at.tocItem?.label })
          setTocItem(at.tocItem ?? null)
          // 'anchor' is the same place in a new layout (window or appearance).
          if (restoring.current || reason === 'anchor' || (reason === 'scroll' && !scrolling.current)) return
          moved({
            location: at.cfi,
            progress,
            finished: progress > 0.995,
            koreaderPosition: syncsWithKoreader ? toKoreaderPosition(index, range) : undefined,
          })
        }) as EventListener)
        cleanup.push(followScrolling(v, scrolling))
        let unrolled = false
        v.addEventListener('load', ((e: CustomEvent<{ doc: Document; index: number }>) => {
          const { doc, index } = e.detail
          if (look.current.settings.align !== 'book') keepCentered(doc)
          // Chrome takes 10 to 40 seconds to lay out a very long chapter in columns, but well under one if it has been
          // laid out without them before. So it starts as in scroll mode and changes to pages at once.
          unrolled = !v.isFixedLayout && look.current.settings.flow === 'pages' && (v.book.sections[index]?.size ?? 0) > BIG_SECTION
          if (unrolled) v.renderer.setAttribute('flow', 'scrolled')
          setMenu((m) => (m?.kind === 'selection' ? null : m))
          doc.addEventListener('keydown', (key) => handlers.current.onKey(key))
          doc.addEventListener('pointerdown', () => handlers.current.closePopover())
          if (!v.isFixedLayout) watchSelection(doc, () => readSelection(doc, index))
        }) as EventListener)
        // The layer for marks is put on the page right after this event.
        v.addEventListener('create-overlay', () => queueMicrotask(() => {
          if (unrolled) v.renderer.setAttribute('flow', bookLayout(look.current.settings).flow)
          unrolled = false
          draw()
        }))
        v.addEventListener('show-annotation', ((e: CustomEvent<{ value: string; range: Range }>) => {
          const selection = e.detail.range.startContainer.ownerDocument?.getSelection()
          if (selection?.isCollapsed !== false) handlers.current.onMark(Number(e.detail.value), screenRect(e.detail.range))
        }) as EventListener)
        // Books may link to anything, scripts included.
        v.addEventListener('external-link', ((e: CustomEvent<{ href: string }>) => {
          e.preventDefault()
          if (/^(https?:|mailto:)/i.test(e.detail.href)) window.open(e.detail.href, '_blank', 'noopener,noreferrer')
        }) as EventListener)
        setToc(v.book.toc ?? [])
        setFlows(!v.isFixedLayout)
        setHasText(v.book.sections.some((s) => s.createDocument))
        applyLook()
        restoring.current = true
        await showPosition(v, progress)
        restoring.current = false
        if (cancelled) return
        setLoading(false)
        focusBook()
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
      for (const run of cleanup) run()
      try {
        view.current?.close()
      } catch {
        // Closed before a page was shown.
      }
      view.current = null
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [bookId, fileName, converted, load, start, stop])

  const goElsewhere = async () => {
    const v = view.current
    if (!v || !elsewhere) return
    accept()
    restoring.current = true
    await showPosition(v, elsewhere)
    restoring.current = false
  }

  // ------------------------------------------------------------------ search

  const find = useCallback(async (query: string, signal: AbortSignal, onChange: (state: SearchState<Placed>) => void) => {
    const v = view.current
    if (!v) return
    const { sections } = v.book
    await searchBook<Placed, TextMap>({
      query, signal, onChange, sections: sections.length,
      read: async (index) => {
        const doc = await sections[index].createDocument?.()
        return doc && chapterOf(doc).map
      },
      locate: (index, match, map) => {
        const range = rangeOf(map, match.start, match.end)
        return { place: { index, cfi: v.getCFI(index, range) }, chapter: v.getProgressOf(index, range).tocItem?.label?.trim() }
      },
    })
  }, [])

  /** Shows a place, and closes the side panel if it covers it. */
  const showPlace = useCallback(async (at: Placed) => {
    await go(at.index, (v) => v.goTo(at.cfi))
    draw()
    const v = view.current
    const doc = v?.renderer.getContents()[0]?.doc
    const range = doc && rangeIn(v, doc, at.cfi)
    const side = document.querySelector('[data-side-panel]')?.getBoundingClientRect()
    // A place without length has no reliable rectangle.
    if (side && (!range || range.collapsed || screenRect(range).right > side.left)) panels.close()
  }, [go, draw, panels])

  const search = useBookSearch(find, useCallback((hit: SearchHit<Placed> | undefined) => {
    found.current = hit?.place ?? null
    if (hit) void showPlace(hit.place)
    else draw()
  }, [showPlace, draw]))

  // ------------------------------------------------------------------ marks

  const failed = useCallback((e: unknown) => {
    const code = e instanceof ApiError ? (e.body as { code?: string } | undefined)?.code : undefined
    setNotice(code === 'tooManyMarks' ? t('reader.tooManyMarks') : t('reader.notSaved'))
  }, [t])

  const create = useCallback(async (mark: NewMark, index: number) => {
    const saved = await add({ ...mark, chapter: mark.chapter && cut(mark.chapter.trim(), 300) })
    setPlaced((known) => new Map(known).set(saved.id, { index, cfi: saved.location }))
    return saved
  }, [add])

  /** The bookmarks on the page being shown. */
  const here = useMemo(() => {
    const v = view.current
    if (!v || !place) return []
    return marks.filter((mark) => {
      const at = placed.get(mark.id)
      if (mark.kind !== 'bookmark' || at?.index !== place.index) return false
      if (at.cfi === place.cfi) return true
      const doc = place.range?.startContainer.ownerDocument
      const range = doc && rangeIn(v, doc, at.cfi)
      return !!range && startsOn(v, range)
    })
  }, [marks, placed, place])

  const toggleBookmark = async () => {
    const v = view.current
    if (!v || !place) return
    try {
      if (here.length) {
        await Promise.all(here.map((m) => remove(m.id)))
        return
      }
      const doc = place.range?.startContainer.ownerDocument
      const map = !v.isFixedLayout && doc ? chapterOf(doc).map : undefined
      const at = map && place.range ? pageStart(map, place.range) : undefined
      await create({
        kind: 'bookmark',
        location: at ? v.getCFI(place.index, at) : place.cfi,
        progress: progressOf(v, place, map, at),
        chapter: place.chapter,
        ...(at && map && describe(map, at, true)),
      }, place.index)
    } catch (e) {
      failed(e)
    }
  }

  /** The selected passage as a highlight, not saved yet. */
  const fromSelection = (color: MarkColor): { mark: NewMark; index: number } | undefined => {
    const v = view.current
    const doc = menu?.kind === 'selection' && menu.range.startContainer.ownerDocument
    if (!v || !doc || !place || menu.kind !== 'selection') return undefined
    const { map } = chapterOf(doc)
    const range = tidy(map, menu.range)
    if (!range) return undefined
    const text = describe(map, range)
    if (!text.quote || text.quote.length > MAX_QUOTE) {
      setNotice(t('reader.tooLong'))
      return undefined
    }
    return {
      index: menu.index,
      mark: {
        kind: 'highlight', color, ...text,
        location: v.getCFI(menu.index, range),
        progress: progressOf(v, place, map, range),
        chapter: v.getProgressOf(menu.index, range).tocItem?.label ?? place.chapter,
      },
    }
  }

  const deselect = () => {
    for (const { doc } of view.current?.renderer.getContents() ?? []) doc?.getSelection()?.removeAllRanges()
    setMenu(null)
  }

  const highlight = async (color: MarkColor) => {
    const made = fromSelection(color)
    if (!made) return
    deselect()
    focusBook()
    try {
      await create(made.mark, made.index)
    } catch (e) {
      failed(e)
    }
  }

  const deleteMark = async (mark: BookMark) => {
    if (mark.note && !confirm(t('reader.confirmDelete'))) return
    setMenu(null)
    try {
      await remove(mark.id)
    } catch (e) {
      failed(e)
    }
  }

  const closeMenu = () => {
    if (!menu) return false
    deselect()
    focusBook()
    return true
  }

  const details = (mark: BookMark) => {
    const names: Record<MarkColor, string> = { yellow: t('reader.yellow'), green: t('reader.green'), blue: t('reader.blue'), pink: t('reader.pink') }
    return `${Math.round(mark.progress * 100)}% · ${names[mark.color]} · ${formatDate(mark.createdAt, i18n.language)}`
  }

  // ------------------------------------------------------------------ keys

  const command = useReaderCommands({
    panels, search, closeMenu,
    onBookmark: canMark && !loading ? () => void toggleBookmark() : undefined,
    hasContents: toc.length > 0, hasMarks: canMark, hasSearch: hasText,
  })
  const onKey = useCallback((e: KeyboardEvent) => {
    if (command(e)) return
    const direction = pageTurn(e)
    const renderer = view.current?.renderer
    if (direction) {
      e.preventDefault()
      turn(direction)
    } else if (renderer?.scrolled && (e.key === 'ArrowDown' || e.key === 'ArrowUp') && !e.shiftKey && !e.ctrlKey && !e.altKey && !e.metaKey && !(e.target as Element).closest?.('[data-reader-panel]')) {
      e.preventDefault()
      scrolling.current = true
      renderer.containerPosition += e.key === 'ArrowDown' ? 60 : -60
    }
  }, [command, turn])
  useEffect(() => {
    handlers.current = {
      onKey,
      closePopover: () => panels.open === 'appearance' && panels.close(),
      onMark: (id, rect) => {
        const mark = marks.find((m) => m.id === id)
        if (mark) setMenu({ kind: 'note', rect, mark })
      },
    }
  })
  useEffect(() => {
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onKey])

  const pickMark = (mark: BookMark) => {
    const at = placed.get(mark.id)
    if (at) void showPlace(at)
  }

  return (
    <ReaderFrame
      bookId={book.id}
      title={book.title}
      subtitle={place?.chapter}
      theme={theme}
      panels={panels}
      appearance={flows ? <BookAppearance settings={settings} onChange={change} /> : <ThemeChoice value={settings.theme} onChange={(value) => change({ ...settings, theme: value })} />}
      marks={canMark && (
        <MarksPanel
          marks={marks} missing={new Set(marks.filter((m) => placed.get(m.id) === null).map((m) => m.id))}
          onPick={pickMark} onEdit={edit} onDelete={(mark) => void deleteMark(mark)}
          onExport={() => saveMarkdown(title, marksToMarkdown(title, book.authors.map((a) => displayName(a.name)), marks, details))}
        />
      )}
      search={hasText ? (search as never) : undefined}
      bookmarked={here.length > 0}
      onBookmark={canMark && !loading ? () => void toggleBookmark() : undefined}
      toc={toc}
      tocHref={tocItem?.href}
      onPick={(href) => {
        panels.close()
        void go(sectionOf(view.current, href), (v) => v.goTo(href))
      }}
      onTurn={turn}
      fraction={place?.progress ?? 0}
      loading={loading || busy}
      error={error}
      notice={notice}
      onNoticeClose={() => setNotice('')}
      elsewhere={elsewhere}
      onGoThere={goElsewhere}
      onStayHere={keep}
    >
      <div ref={host} className="min-w-0 flex-1" style={{ '--overlayer-highlight-opacity': 'var(--mark-opacity)' } as React.CSSProperties} />
      {menu?.kind === 'selection' && (
        <SelectionMenu
          rect={menu.rect} canMark={canMark}
          onHighlight={(color) => void highlight(color)}
          onNote={() => {
            const made = fromSelection('yellow')
            if (made) setMenu({ kind: 'note', rect: menu.rect, mark: made.mark })
          }}
          onCopy={() => {
            void navigator.clipboard?.writeText(menu.range.toString())
            closeMenu()
          }}
          onFind={() => {
            const text = menu.range.toString().replace(/\s+/g, ' ').trim()
            deselect()
            panels.show('search')
            search.search(cut(text, 200))
          }}
        />
      )}
      {menu?.kind === 'note' && (
        <NearText key={'id' in menu.mark ? menu.mark.id : 'new'} rect={menu.rect} width={340} height={225} className="p-3 sm:w-[340px]" role="dialog" aria-label={t('reader.highlight')}>
          <NoteEditor
            color={menu.mark.color ?? 'yellow'} note={menu.mark.note} onCancel={() => void closeMenu()}
            onDelete={'id' in menu.mark ? () => void deleteMark(menu.mark as BookMark) : undefined}
            onSave={async (values) => {
              const { mark } = menu
              if ('id' in mark) await edit(mark.id, values)
              else await create({ ...mark, ...values }, sectionOf(view.current, mark.location) ?? 0)
              closeMenu()
            }}
          />
        </NearText>
      )}
    </ReaderFrame>
  )
}

const drawnKeys = new WeakMap<object, Set<string>>()
const keysOf = (overlayer: object) => drawnKeys.get(overlayer) ?? []

function sectionOf(v: FoliateView | null, target: string): number | undefined {
  try {
    const index = v?.resolveNavigation(target)?.index
    return typeof index === 'number' ? index : undefined
  } catch {
    return undefined
  }
}

/** Progress at a passage, by its place in the text; the page's own where that is not known. */
function progressOf(v: FoliateView, place: Place, map: TextMap | undefined, range: Range | undefined): number {
  if (!map?.raw || !range) return place.progress
  const node = map.nodes.indexOf(range.startContainer as Text)
  if (node < 0) return place.progress
  return inBook(v, place.index, (map.starts[node] + range.startOffset) / map.raw.length) ?? place.progress
}

/** Reports a selection once it rests, and when it goes. */
function watchSelection(doc: Document, onChange: () => void) {
  let pressed = false
  let timer: ReturnType<typeof setTimeout>
  const soon = (delay: number) => {
    clearTimeout(timer)
    timer = setTimeout(() => !pressed && doc.defaultView && onChange(), delay)
  }
  doc.addEventListener('pointerdown', () => { pressed = true })
  // On touch screens the handles of a selection are dragged without pointer events of ours.
  for (const end of ['pointerup', 'pointercancel']) doc.addEventListener(end, () => { pressed = false; soon(30) })
  doc.addEventListener('selectionchange', () => soon(250))
}

/**
 * Continuous scrolling: foliate shows one section at a time, so scrolling on at its end leads to the next one. Also tells
 * scrolling by the user from scrolling by a new layout, and makes foliate notice the end of every scroll.
 */
function followScrolling(v: FoliateView, byUser: { current: boolean }): () => void {
  const { renderer } = v
  const inPlay = () => { byUser.current = true }
  const layoutChanged = () => { byUser.current = false }
  const edge = (down: boolean) => (down ? renderer.viewSize - renderer.end <= 2 : renderer.start <= 0)
  const leave = (down: boolean) => void (down ? v.next() : v.prev())

  let lastWheel = 0
  let pushed = 0
  let rested = false
  const onWheel = (e: WheelEvent) => {
    inPlay()
    if (!renderer.scrolled || e.ctrlKey || !e.deltaY) return
    const down = e.deltaY > 0
    const pause = e.timeStamp - lastWheel
    lastWheel = e.timeStamp
    if (!edge(down)) {
      pushed = 0
      rested = false
      return
    }
    // The swing of the scroll that reached the end must not go on into the next section.
    if (pause > 250) rested = true
    pushed += Math.abs(e.deltaY)
    if (pushed < (rested ? 80 : 1500)) return
    pushed = 0
    rested = false
    leave(down)
  }

  let touch: { y: number; top: boolean; bottom: boolean } | undefined
  const onTouchStart = (e: TouchEvent) => {
    inPlay()
    touch = renderer.scrolled && e.touches.length === 1 ? { y: e.touches[0].screenY, top: edge(false), bottom: edge(true) } : undefined
  }
  const onTouchEnd = (e: TouchEvent) => {
    const by = touch ? touch.y - e.changedTouches[0].screenY : 0
    const selecting = (e.target as Node | null)?.ownerDocument?.getSelection()?.isCollapsed === false
    if (!selecting && ((by > 60 && touch?.bottom) || (by < -60 && touch?.top))) leave(by > 0)
    touch = undefined
  }

  const listen = (target: EventTarget) => {
    const passive = { passive: true }
    target.addEventListener('wheel', onWheel as EventListener, passive)
    target.addEventListener('touchstart', onTouchStart as EventListener, passive)
    target.addEventListener('touchend', onTouchEnd as EventListener, passive)
    target.addEventListener('pointerdown', inPlay, passive)
  }
  listen(renderer)
  v.addEventListener('load', ((e: CustomEvent<{ doc: Document }>) => listen(e.detail.doc)) as EventListener)
  window.addEventListener('resize', layoutChanged)

  // foliate skips the first scroll after it has placed the page itself. A pixel more makes it look again.
  let timer: ReturnType<typeof setTimeout>
  let nudged = false
  renderer.addEventListener('scroll', () => {
    clearTimeout(timer)
    if (!renderer.scrolled || !byUser.current) return
    timer = setTimeout(() => {
      if (nudged || !byUser.current || !v.isConnected) return
      nudged = true
      renderer.containerPosition += edge(true) ? -1 : 1
    }, 400)
  })
  renderer.addEventListener('relocate', ((e: CustomEvent<Relocation>) => {
    if (e.detail.reason === 'anchor') return
    clearTimeout(timer)
    nudged = false
  }) as EventListener)
  return () => {
    clearTimeout(timer)
    window.removeEventListener('resize', layoutChanged)
  }
}
