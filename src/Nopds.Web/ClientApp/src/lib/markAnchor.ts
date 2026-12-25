import { fold, offsetOf, passage, rangeOf, type Folded, type TextMap } from './textMap'

/** A passage as it is saved: the text and a little of what is around it. */
export interface Anchor { quote?: string; before?: string; after?: string }

export const MAX_QUOTE = 10_000
const CONTEXT = 80
/** How much of a page's text a bookmark remembers. */
const PLACE = 120
/** A shorter passage occurs too often to be placed by its text alone. */
const TELLING = 16

const key = (text: string | undefined) => fold(text ?? '', { spaces: false }).text

/** Cuts without splitting a character in two. */
export const cut = (text: string, length: number) => (text.length <= length ? text : text.slice(0, length).replace(/[\ud800-\udbff]$/, ''))
const cutStart = (text: string, length: number) => (text.length <= length ? text : text.slice(-length).replace(/^[\udc00-\udfff]/, ''))

/** Describes the selected text; without `range`'s end, the place where it starts. */
export function describe(map: TextMap, range: Range, place = false): Anchor {
  const start = offsetOf(map, range.startContainer, range.startOffset)
  const end = place ? start : offsetOf(map, range.endContainer, range.endOffset)
  const quote = place ? cut(passage(map.raw, start, start + PLACE * 2), PLACE) : passage(map.raw, start, end)
  return {
    quote: quote || undefined,
    before: cutStart(passage(map.raw, Math.max(0, start - CONTEXT), start), CONTEXT) || undefined,
    after: place ? undefined : cut(passage(map.raw, end, end + CONTEXT), CONTEXT) || undefined,
  }
}

/** A chapter prepared for looking up several passages. */
export interface Chapter { map: TextMap; folded: Folded }

export const chapter = (map: TextMap): Chapter => ({ map, folded: fold(map.raw, { spaces: false }) })

/** Whether the saved passage is at `range`, or for a place, starts there. */
export function matches({ map, folded }: Chapter, anchor: Anchor, range: Range): boolean {
  const quote = key(anchor.quote)
  if (!quote) return true
  const start = offsetOf(map, range.startContainer, range.startOffset)
  // The first character at or after the start.
  let low = 0
  let high = folded.at.length
  while (low < high) {
    const mid = (low + high) >> 1
    if (folded.at[mid] < start) low = mid + 1
    else high = mid
  }
  return folded.text.startsWith(quote, low)
}

const common = (a: string, b: string) => {
  let n = 0
  while (n < a.length && n < b.length && a[n] === b[n]) n++
  return n
}
const reversed = (s: string) => [...s].reverse().join('')

export interface Found {
  range: Range
  /** How much of the surroundings agrees, to choose between chapters. */
  score: number
}

/** Finds a passage by its text. Of several, the one with the most familiar surroundings; none if nothing tells them apart. */
export function find({ map, folded }: Chapter, anchor: Anchor): Found | undefined {
  const quote = key(anchor.quote)
  if (!quote) return undefined
  const before = reversed(key(anchor.before))
  const after = key(anchor.after)
  let best = -1
  let score = -1
  for (let i = folded.text.indexOf(quote); i >= 0; i = folded.text.indexOf(quote, i + 1)) {
    const s = common(before, reversed(folded.text.slice(Math.max(0, i - before.length), i)))
      + common(after, folded.text.slice(i + quote.length, i + quote.length + after.length))
    if (s > score) [best, score] = [i, s]
  }
  if (best < 0 || (quote.length < TELLING && score < Math.min(TELLING, before.length + after.length))) return undefined
  return { range: rangeOf(map, folded.at[best], folded.at[best + quote.length - 1] + 1), score }
}
