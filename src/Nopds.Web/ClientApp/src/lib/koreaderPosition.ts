/**
 * Converts reading positions in EPUBs between the DOM of a chapter and KOReader's position strings, such as
 * `/body/DocFragment[3]/body/div[1]/p[12]/text()[1].42`: the 3rd spine item, then element names with their
 * 1-based index among siblings of that name, then a text node and a character offset in it.
 *
 * KOReader builds its own DOM. Elements match the source, text nodes not always:
 * - runs of spaces, tabs and line breaks become one space;
 * - blank text at the start of a block, and in some elements anywhere, is dropped;
 * - text longer than 8192 characters of source is split.
 * A string that KOReader cannot resolve sends it to the start of the book, so whenever a text node or offset
 * is uncertain, the position goes to the enclosing element instead.
 */

const XHTML = 'http://www.w3.org/1999/xhtml'
const SAFE_SOURCE_LENGTH = 7900
const ELEMENT_NAME = /^[a-z][a-z0-9_-]*$/
const INLINE = new Set('a abbr acronym b bdi bdo big cite code del dfn em font i ins kbd label mark q s samp small span strike strong sub sup time tt u var'.split(' '))

const isElement = (n: Node | null | undefined): n is Element => n?.nodeType === 1
const isText = (n: Node | null | undefined): n is Text => n?.nodeType === 3
const isSpace = (c: string) => c === ' ' || c === '\n' || c === '\t' || c === '\r'
const isBlank = (s: string) => /^[ \n\t\r]*$/.test(s)

/** Longest this character can be in the file, when written as an entity (`&#128512;`, `&quot;`). */
const sourceLength = (c: string) => (/[&<>"']/.test(c) ? 6 : c > '\u{7e}' ? 9 : 1)

/** KOReader string for the start of `range` in spine item `index`; without a range (fixed layout), for the whole page. */
export function toKoreaderPosition(index: number, range: Range | null | undefined): string | undefined {
  const start = `/body/DocFragment[${index + 1}]/body`
  if (!range) return start
  const doc = range.startContainer.ownerDocument
  // Broken XHTML is repaired differently here and in KOReader.
  if (!doc?.body || doc.contentType === 'text/html') return undefined

  let node: Node = range.startContainer
  let offset = range.startOffset
  if (isElement(node)) {
    const child: Node | undefined = node.childNodes[offset]
    if (isElement(child) || isText(child)) node = child
    offset = 0
  }
  if (!doc.body.contains(node)) return undefined

  let element = isElement(node) ? node : node.parentElement!
  while (element.namespaceURI !== XHTML) element = element.parentElement!

  let path = isText(node) && node.parentNode === element ? textStep(node, offset, element) : ''
  for (let e = element; e !== doc.body; e = e.parentElement!) {
    const name = e.localName.toLowerCase()
    if (!ELEMENT_NAME.test(name)) return undefined
    let n = 1
    for (let s = e.previousElementSibling; s; s = s.previousElementSibling) if (s.localName.toLowerCase() === name) n++
    path = `/${name}[${n}]${path}`
  }
  return start + path
}

function textStep(node: Text, offset: number, parent: Element): string {
  if (isBlank(node.data) || preservesSpace(parent)) return ''
  let n = 1
  for (let s = node.previousSibling; s; s = s.previousSibling) {
    if (s.nodeType === 4) return ''
    if (!isText(s)) continue
    if (isBlank(s.data) || isText(s.nextSibling) || [...s.data].reduce((sum, c) => sum + sourceLength(c), 0) > SAFE_SOURCE_LENGTH) return ''
    n++
  }

  let count = 0
  let source = 0
  let position = 0
  let afterSpace = false
  for (const c of node.data) {
    if (position >= offset) break
    source += sourceLength(c)
    if (source > SAFE_SOURCE_LENGTH) break
    position += c.length
    if (!(isSpace(c) && afterSpace)) count++
    afterSpace = isSpace(c)
  }
  const longest = [...node.data.replace(/[ \n\t\r]+/g, ' ').trim()].length
  return `/text()[${n}].${Math.min(count, longest)}`
}

function preservesSpace(element: Element): boolean {
  if (element.closest('pre, textarea')) return true
  const space = element.ownerDocument.defaultView?.getComputedStyle(element).whiteSpace
  return !!space && /pre|break-spaces/.test(space)
}

export interface KoreaderPosition {
  /** Spine item, from 0. */
  index: number
  /** Elements below the chapter's body. */
  steps: { name: string; n: number }[]
  /** Text node in the last element, from 1. */
  text?: number
  offset: number
}

export function parseKoreaderPosition(position: string | null | undefined): KoreaderPosition | undefined {
  const m = /^\/body(?:\[1\])?\/DocFragment(?:\[([1-9]\d*)\])?(?:\/body(?:\[1\])?((?:\/[^/.]+)*))?(?:\.(\d+))?$/.exec(position ?? '')
  if (!m) return undefined
  const result: KoreaderPosition = { index: Number(m[1] ?? 1) - 1, steps: [], offset: Number(m[3] ?? 0) }
  for (const part of (m[2] ?? '').split('/').slice(1)) {
    const step = /^([A-Za-z][\w-]*|text\(\))(?:\[([1-9]\d*)\])?$/.exec(part)
    if (!step || result.text) return undefined
    const n = Number(step[2] ?? 1)
    if (step[1] === 'text()') result.text = n
    else result.steps.push({ name: step[1].toLowerCase(), n })
  }
  return result
}

/** The place in a chapter's document, as a collapsed range in visible text; undefined when the document has no such place. */
export function resolveKoreaderPosition(doc: Document, position: KoreaderPosition): Range | undefined {
  if (!doc.body) return undefined
  let element: Element = doc.body
  for (const { name, n } of position.steps) {
    const next = [...element.children].filter((e) => e.localName.toLowerCase() === name)[n - 1]
    if (!next) return undefined
    element = next
  }

  let node = position.text ? keptTexts(element)[position.text - 1] : undefined
  let raw = 0
  if (node) raw = rawOffset(node.data, position.offset)
  else {
    const walker = doc.createTreeWalker(doc.body, NodeFilter.SHOW_TEXT)
    walker.currentNode = element
    do node = (walker.nextNode() as Text | null) ?? undefined
    while (node && isBlank(node.data))
  }
  if (!node) return undefined

  // Collapsed white space has no place on the page: take the next visible character, or the last one.
  while (raw < node.length && isSpace(node.data[raw])) raw++
  while (raw > 0 && (raw >= node.length || isSpace(node.data[raw]))) raw--
  const range = doc.createRange()
  range.setStart(node, raw)
  range.collapse(true)
  return range
}

/** The text nodes KOReader keeps, as far as it can be told without its styles. */
function keptTexts(element: Element): Text[] {
  const first = element.firstChild
  return [...element.childNodes].filter(isText).filter((t) => t !== first || !isBlank(t.data) || INLINE.has(element.localName))
}

function rawOffset(text: string, offset: number): number {
  let raw = 0
  let count = 0
  let afterSpace = false
  for (const c of text) {
    const counts = !(isSpace(c) && afterSpace)
    if (counts && count === offset) break
    if (counts) count++
    afterSpace = isSpace(c)
    raw += c.length
  }
  return raw
}
