import type { BookSummary, ReadingStatus } from '../api/types'

/** The same data with the status of one book changed wherever it occurs; parts without it are not copied. */
export function withStatus<T>(data: T, id: number, status: ReadingStatus): T {
  if (Array.isArray(data)) {
    const next = data.map((x) => withStatus(x, id, status))
    return next.some((x, i) => x !== data[i]) ? (next as T) : data
  }
  if (!data || typeof data !== 'object') return data
  if (isBook(data)) {
    return data.id === id ? { ...data, reading: { progress: data.reading?.progress ?? 0, status } } : data
  }
  const entries = Object.entries(data)
  const next = entries.map(([k, v]) => [k, withStatus(v, id, status)] as const)
  return next.some(([, v], i) => v !== entries[i][1]) ? (Object.fromEntries(next) as T) : data
}

const isBook = (x: object): x is BookSummary => 'id' in x && 'fileName' in x && 'libraryId' in x && 'editions' in x

/** Whether a cached query lists the user's own books, so a new status or shelf may add or remove some. */
export function isPersonalList(key: readonly unknown[]): boolean {
  if (key[0] === 'shelves' || key[0] === 'shelf') return true
  return key[0] === 'books' && key.some((k) => k === 'reading' || k === 'news' || (!!k && typeof k === 'object' && ('status' in k || 'onShelf' in k || 'news' in k)))
}

/** Progress worth showing: of a book being read, or opened and not marked as anything else. */
export function shownProgress(book: BookSummary): number | undefined {
  const { status, progress } = book.reading ?? {}
  return progress !== undefined && progress >= 0.01 && (status === 'reading' || status === 'none') ? progress : undefined
}

/** Ids with the one at `index` moved by one place; the same list at either end. */
export function moved(ids: number[], index: number, by: -1 | 1): number[] {
  const to = index + by
  if (to < 0 || to >= ids.length) return ids
  const next = [...ids]
  ;[next[index], next[to]] = [next[to], next[index]]
  return next
}
