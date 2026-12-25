import type { BookSummary, NamedCount, Page } from '../api/types'

/**
 * What the search page shows of its three searches. The server answers a search without matches with similar
 * names, separately for books, authors and series; next to real matches those would only be noise
 * ("Coma" is a book, not a misspelt author).
 */
export function pickResults(
  books: Page<BookSummary>[] | undefined,
  authors: Page<NamedCount>[] | undefined,
  series: Page<NamedCount>[] | undefined,
  filtered: boolean,
) {
  const items = <T,>(pages: Page<T>[] | undefined) => pages?.flatMap((p) => p.items) ?? []
  const isSimilar = (pages: Page<unknown>[] | undefined) => !!pages?.[0]?.similar
  const matches = (pages: Page<unknown>[] | undefined) => !isSimilar(pages) && !!pages?.[0]?.items.length
  // With filters on, "no books" may just mean that the matching ones are filtered out.
  const hideSimilar = matches(books) || matches(authors) || matches(series) || (filtered && !isSimilar(books))
  const pick = <T,>(pages: Page<T>[] | undefined) => (hideSimilar && isSimilar(pages) ? [] : items(pages))
  const result = { books: pick(books), authors: pick(authors), series: pick(series) }
  return { ...result, similar: !hideSimilar && result.books.length + result.authors.length + result.series.length > 0 }
}
