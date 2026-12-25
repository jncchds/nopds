import { fold, passage, textMap, type TextMap } from './textMap'

export interface Match {
  /** Offsets in the raw text. */
  start: number
  end: number
  before: string
  text: string
  after: string
}

const CONTEXT = 50

/**
 * Finds `query` in text, whatever the case, spaces, kind of quotes and line breaks. Overlapping matches count once.
 * foliate-js has a search too, but it stops the page for about a second in a big chapter and its fast variant fails on a
 * match at the end of a chapter.
 */
export function findText(raw: string, query: string, limit = Infinity): Match[] {
  const needle = fold(query).text.trim()
  const matches: Match[] = []
  if (!needle) return matches
  const { text, at } = fold(raw)
  for (let i = text.indexOf(needle); i >= 0 && matches.length < limit; i = text.indexOf(needle, i + needle.length)) {
    const start = at[i]
    const end = at[i + needle.length - 1] + 1
    const from = Math.max(0, i - CONTEXT)
    const to = Math.min(text.length, i + needle.length + CONTEXT)
    const before = raw.slice(at[from], start)
    const after = raw.slice(end, to < text.length ? at[to] : raw.length)
    matches.push({
      start,
      end,
      before: (from > 0 ? '…' : '') + line(before).trimStart(),
      text: passage(raw, start, end).replace(/\n/g, ' '),
      after: line(after).trimEnd() + (to < text.length ? '…' : ''),
    })
  }
  return matches
}

/** One line; the space next to the match stays. */
const line = (text: string) => text.replace(/\u00ad/g, '').replace(/\s+/g, ' ')

export interface SearchHit<P> extends Match {
  place: P
  chapter?: string
}

export interface SearchState<P> {
  query: string
  hits: SearchHit<P>[]
  /** 0 to 1. */
  progress: number
  running: boolean
  /** There were more matches than are listed. */
  limited: boolean
  failed?: boolean
}

export const MAX_HITS = 500

interface Section { raw: string; map?: TextMap }

interface SearchOptions<P> {
  query: string
  sections: number
  /** The text of a section; undefined when it has none. */
  read(index: number): Promise<Document | Section | undefined>
  /** Where a match is, for going there, and its chapter. */
  locate(index: number, match: Match, map: TextMap | undefined): { place: P; chapter?: string }
  signal: AbortSignal
  onChange(state: SearchState<P>): void
}

const pause = () => new Promise<void>((resolve) => setTimeout(resolve))

/** Searches a book section by section and reports as it goes; between sections, and every few matches, the page can breathe. */
export async function searchBook<P>({ query, sections, read, locate, signal, onChange }: SearchOptions<P>): Promise<void> {
  const state: SearchState<P> = { query, hits: [], progress: 0, running: true, limited: false }
  let since = performance.now()
  const breathe = async () => {
    if (performance.now() - since < 12) return
    onChange({ ...state, hits: [...state.hits] })
    await pause()
    since = performance.now()
  }
  for (let index = 0; index < sections && !state.limited; index++) {
    if (signal.aborted) return
    try {
      const source = await read(index)
      if (signal.aborted) return
      if (source) {
        const map = 'nodeType' in source ? textMap(source) : source.map
        const raw = 'nodeType' in source ? map!.raw : source.raw
        await breathe()
        for (const match of findText(raw, query, MAX_HITS + 1 - state.hits.length)) {
          if (signal.aborted) return
          if (state.hits.length === MAX_HITS) {
            state.limited = true
            break
          }
          state.hits.push({ ...match, ...locate(index, match, map) })
          await breathe()
        }
      }
    } catch (e) {
      if (signal.aborted) return
      // One unreadable chapter must not end the search.
      console.warn(e)
      state.failed = true
    }
    state.progress = (index + 1) / sections
    await breathe()
  }
  if (!signal.aborted) onChange({ ...state, running: false })
}
