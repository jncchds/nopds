import type { BookMark, Progress } from '../api/types'
import type { TocItem } from '../components/reader/ReaderFrame'
import { parseKoreaderPosition, resolveKoreaderPosition } from './koreaderPosition'
import { chapter, describe, find, matches, type Chapter } from './markAnchor'
import { offsetOf, rangeOf, textMap, type TextMap } from './textMap'

/** The parts of foliate-js that are used, which has no types of its own. */
export interface FoliateView extends HTMLElement {
  open(book: File | Blob): Promise<void>
  close(): void
  init(opts: { lastLocation?: string; showTextStart?: boolean }): Promise<void>
  /** Resolves to undefined when the target cannot be shown. */
  goTo(target: string): Promise<unknown>
  goToFraction(fraction: number): Promise<void>
  next(distance?: number): Promise<void>
  prev(distance?: number): Promise<void>
  getCFI(index: number, range?: Range): string
  resolveNavigation(target: string): { index: number; anchor?: (doc: Document) => Range | Element | number } | undefined
  getProgressOf(index: number, range?: Range): { tocItem?: TocItem | null }
  getSectionFractions(): number[]
  lastLocation?: { fraction?: number; cfi: string; range?: Range | null; tocItem?: TocItem | null }
  /** Pages with a fixed layout: comics and some picture books. */
  isFixedLayout: boolean
  book: { toc?: TocItem[]; dir?: string; sections: { createDocument?: () => Promise<Document>; size?: number }[] }
  renderer: Renderer
}

export interface Overlayer {
  add(key: string, range: Range, draw: (rects: unknown, options?: object) => SVGElement, options?: object): void
  remove(key: string): void
}

interface Renderer extends HTMLElement {
  setStyles?(css: string | [string, string]): void
  getContents(): { index?: number; doc?: Document; overlayer?: Overlayer }[]
  focusView?(): void
  scrolled?: boolean
  size: number
  viewSize: number
  start: number
  end: number
  /** Scrolls when set. */
  containerPosition: number
}

export interface Relocation { reason?: string; index: number; range?: Range | null }

/** Shows a saved position: the exact place when it can be found, else the percentage, else the start of the text. */
export async function showPosition(v: FoliateView, p: Progress | undefined) {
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

/** How far the book is read at the end of the page; foliate counts to the start of the screen when scrolling. */
export function progressAt(v: FoliateView, index: number): number {
  const { scrolled, viewSize, end } = v.renderer
  const known = v.lastLocation?.fraction ?? 0
  if (!scrolled || !(viewSize > 0)) return known
  return Math.min(1, inBook(v, index, Math.min(1, end / viewSize)) ?? known)
}

/** A fraction of a section as a fraction of the book. */
export function inBook(v: FoliateView, index: number, fraction: number): number | undefined {
  const fractions = v.getSectionFractions()
  const from = fractions[index]
  const to = fractions[index + 1]
  return from === undefined || to === undefined ? undefined : from + fraction * (to - from)
}

const chapters = new WeakMap<Document, Chapter>()

/** The text of a document, read once. */
export function chapterOf(doc: Document): Chapter {
  let known = chapters.get(doc)
  if (!known) chapters.set(doc, (known = chapter(textMap(doc))))
  return known
}

/** The range without the spaces around it, from text to text, so that its position is the same however it was selected. */
export function tidy(map: TextMap, range: Range): Range | undefined {
  let start = offsetOf(map, range.startContainer, range.startOffset)
  let end = offsetOf(map, range.endContainer, range.endOffset)
  while (start < end && /\s/.test(map.raw[start])) start++
  while (end > start && /\s/.test(map.raw[end - 1])) end--
  return start < end ? rangeOf(map, start, end) : undefined
}

/** Where the text of a page starts, as a range without length; undefined for a page without text. */
export function pageStart(map: TextMap, visible: Range): Range | undefined {
  const range = tidy(map, visible)
  range?.collapse(true)
  return range
}

export { describe }

export interface Placed { index: number; cfi: string }

const pause = () => new Promise<void>((resolve) => setTimeout(resolve))

/**
 * Finds the marks in this copy of the book: where they were saved, else by their text. Those that are nowhere are null.
 * Only chapters that are needed are read, one at a time.
 */
export async function placeMarks(v: FoliateView, marks: BookMark[], signal: AbortSignal): Promise<Map<number, Placed | null>> {
  const placed = new Map<number, Placed | null>()
  const { sections } = v.book
  const read = async (index: number) => {
    try {
      const doc = await sections[index]?.createDocument?.()
      return doc && chapterOf(doc)
    } catch {
      return undefined
    }
  }
  const at = new Map<number, BookMark[]>()
  const lost: BookMark[] = []
  for (const mark of marks) {
    const index = v.resolveNavigation(mark.location)?.index
    if (index === undefined || !sections[index]) lost.push(mark)
    else at.set(index, [...(at.get(index) ?? []), mark])
  }
  for (const [index, here] of at) {
    if (signal.aborted) return placed
    const text = here.some((m) => m.quote) ? await read(index) : undefined
    for (const mark of here) {
      if (!mark.quote || (!text && !sections[index].createDocument) || (text && isAt(v, text, mark))) placed.set(mark.id, { index, cfi: mark.location })
      else lost.push(mark)
    }
    await pause()
  }
  const best = new Map<number, { score: number } & Placed>()
  for (let index = 0; lost.length && index < sections.length; index++) {
    if (signal.aborted) return placed
    const text = await read(index)
    if (!text) continue
    for (const mark of lost) {
      const found = find(text, mark)
      if (!found || found.score <= (best.get(mark.id)?.score ?? -1)) continue
      if (mark.kind === 'bookmark') found.range.collapse(true)
      best.set(mark.id, { score: found.score, index, cfi: v.getCFI(index, found.range) })
    }
    await pause()
  }
  for (const mark of lost) {
    const found = best.get(mark.id)
    placed.set(mark.id, found ? { index: found.index, cfi: found.cfi } : null)
  }
  return placed
}

function isAt(v: FoliateView, text: Chapter, mark: BookMark) {
  const doc = text.map.nodes[0]?.ownerDocument
  const range = doc && rangeIn(v, doc, mark.location)
  try {
    return !!range && matches(text, mark, range)
  } catch {
    return false
  }
}

/** The range a position means in a document of its section. */
export function rangeIn(v: FoliateView, doc: Document, cfi: string): Range | undefined {
  try {
    const target = v.resolveNavigation(cfi)?.anchor?.(doc)
    if (!target || typeof target === 'number') return undefined
    if ('startContainer' in target) return target
    const range = doc.createRange()
    range.selectNodeContents(target)
    return range
  } catch {
    return undefined
  }
}

/** Where a range inside the book's frame is in the window. */
export function screenRect(range: Range): DOMRect {
  const frame = range.startContainer.ownerDocument?.defaultView?.frameElement?.getBoundingClientRect()
  // The first line is where a passage is looked for, the whole of it where a menu must not be.
  const rect = range.getBoundingClientRect()
  return new DOMRect(rect.x + (frame?.x ?? 0), rect.y + (frame?.y ?? 0), rect.width, rect.height)
}

/** Whether the first character of a range is on the page being shown. foliate's own visible range leaves out lines at the edge. */
export function startsOn(v: FoliateView, range: Range): boolean {
  const { startContainer: node, startOffset: offset } = range
  if (!node.isConnected) return false
  const first = range.cloneRange()
  if (node.nodeType === Node.TEXT_NODE && offset < (node as Text).length) first.setEnd(node, offset + 1)
  const { x, y, height } = screenRect(first)
  const box = v.getBoundingClientRect()
  const middle = y + height / 2
  return x >= box.left - 1 && x < box.right && middle >= box.top && middle < box.bottom
}

const CENTERED = 'data-nopds-centered'

/** Marks paragraphs the book centers or sets to the right, so that a chosen alignment leaves them as they are. */
export function keepCentered(doc: Document) {
  // Our own rules, in the last style sheet, must not count.
  const own = doc.head?.querySelector<HTMLStyleElement>('style:last-of-type')
  const sheet = own?.sheet
  if (!sheet || doc.documentElement.hasAttribute(CENTERED)) return
  sheet.disabled = true
  const centered = [...doc.querySelectorAll('p, li, blockquote, dd')].filter((el) => /center|right|end/.test(doc.defaultView!.getComputedStyle(el).textAlign))
  sheet.disabled = false
  doc.documentElement.setAttribute(CENTERED, '')
  for (const el of centered) el.setAttribute(CENTERED, '')
}
