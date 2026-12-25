/**
 * The text of a chapter or page as one string that can be searched, with the way back to the DOM. Used to find text the
 * user searches for, and to find marked passages again in a book whose markup has changed.
 */

const BLOCK = new Set('address article aside blockquote body br caption dd div dl dt figcaption figure footer h1 h2 h3 h4 h5 h6 header hr li main nav ol p pre section table tbody td tfoot th thead title tr ul'.split(' '))
const SKIPPED = new Set(['script', 'style', 'noscript', 'template'])
const SPACE = /\s/
/** Soft hyphens, zero-width characters and stress marks: there for typesetting, nobody types them. */
const INVISIBLE = /\u0301|[\u00ad\u200b-\u200d\u2060\ufeff]/
const APOSTROPHE = /[\u2018\u2019\u02bc\u02b9\u2032`]/
const QUOTE = /[\u201c-\u201f\u00ab\u00bb]/

export interface TextMap {
  /** All text as in the document; a line break stands between blocks. */
  raw: string
  nodes: Text[]
  /** Where each node starts in `raw`. */
  starts: number[]
}

export function textMap(root: Node): TextMap {
  const doc = root.nodeType === Node.DOCUMENT_NODE ? (root as Document) : root.ownerDocument!
  const top = root.nodeType === Node.DOCUMENT_NODE ? ((root as Document).body ?? (root as Document).documentElement) : root
  const nodes: Text[] = []
  const starts: number[] = []
  const parts: string[] = []
  let length = 0
  let apart = false
  const walker = doc.createTreeWalker(top, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT | NodeFilter.SHOW_CDATA_SECTION)
  // By hand, as leaving a block separates text as much as entering one does.
  const isBlock = (node: Node) => node.nodeType === Node.ELEMENT_NODE && BLOCK.has((node as Element).localName.toLowerCase())
  let node: Node | null = walker.currentNode
  while (node) {
    let deeper = true
    if (node.nodeType === Node.ELEMENT_NODE) {
      deeper = !SKIPPED.has((node as Element).localName.toLowerCase())
      apart ||= isBlock(node)
    } else if ((node as Text).data) {
      if (apart && length) {
        parts.push('\n')
        length++
      }
      apart = false
      nodes.push(node as Text)
      starts.push(length)
      parts.push((node as Text).data)
      length += (node as Text).data.length
    }
    let next: Node | null = deeper ? walker.firstChild() : null
    while (!next) {
      next = walker.nextSibling()
      if (next) break
      const parent = walker.currentNode === top ? null : walker.parentNode()
      if (!parent) break
      apart ||= isBlock(parent)
    }
    node = next
  }
  return { raw: parts.join(''), nodes, starts }
}

/** Index of the last node that starts at or before `offset`. */
function nodeAt(starts: number[], offset: number) {
  let low = 0
  let high = starts.length - 1
  while (low < high) {
    const mid = (low + high + 1) >> 1
    if (starts[mid] <= offset) low = mid
    else high = mid - 1
  }
  return low
}

/** The range from one offset in `raw` to another. */
export function rangeOf({ nodes, starts }: TextMap, start: number, end: number): Range {
  const range = nodes[0].ownerDocument.createRange()
  const first = nodeAt(starts, start)
  const last = nodeAt(starts, Math.max(start, end - 1))
  range.setStart(nodes[first], Math.min(start - starts[first], nodes[first].length))
  range.setEnd(nodes[last], Math.min(end - starts[last], nodes[last].length))
  return range
}

/** The offset in `raw` of a point in the document: the point itself in a text node, else the text that follows it. */
export function offsetOf({ raw, nodes, starts }: TextMap, container: Node, offset: number): number {
  const point = container.ownerDocument!.createRange()
  point.setStart(container, offset)
  let low = 0
  let high = nodes.length
  while (low < high) {
    const mid = (low + high) >> 1
    // The first node that ends after the point, or in which the point is.
    if (nodes[mid] !== container && point.comparePoint(nodes[mid], 0) < 0) low = mid + 1
    else high = mid
  }
  if (low === nodes.length) return raw.length
  return nodes[low] === container ? starts[low] + offset : starts[low]
}

/** The text between two offsets for showing: lines without surplus spaces. */
export function passage(raw: string, start: number, end: number): string {
  return raw
    .slice(start, end)
    .replace(/[\u00ad\u200b\u2060\ufeff]/g, '')
    .split(/\n\s*/)
    .map((line) => line.replace(/\s+/g, ' ').trim())
    .filter(Boolean)
    .join('\n')
}

export interface Folded {
  text: string
  /** Where each character of `text` is in the raw text. */
  at: Uint32Array
}

/**
 * Text made comparable: one case, plain quotes and apostrophes, nothing invisible. Spaces become one, or go entirely
 * with `spaces: false`, for comparing passages between two conversions of one book.
 */
export function fold(raw: string, { spaces = true } = {}): Folded {
  const at = new Uint32Array(raw.length)
  const out: string[] = []
  let n = 0
  let space = true
  for (let i = 0; i < raw.length; i++) {
    const c = raw[i]
    if (SPACE.test(c)) {
      if (space || !spaces) continue
      space = true
      at[n++] = i
      out.push(' ')
      continue
    }
    if (c > '\u007f' && INVISIBLE.test(c)) continue
    space = false
    const lower = c.toLowerCase()
    at[n++] = i
    out.push(APOSTROPHE.test(c) ? "'" : QUOTE.test(c) ? '"' : lower.length === 1 ? lower : c)
  }
  return { text: out.join(''), at: at.subarray(0, n) }
}
