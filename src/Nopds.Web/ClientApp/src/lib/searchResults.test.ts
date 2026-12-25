import { describe, expect, it } from 'vitest'
import type { BookSummary, NamedCount, Page } from '../api/types'
import { languageName } from './format'
import { pickResults } from './searchResults'

const page = <T,>(items: unknown[], similar = false): Page<T>[] => [{ items: items as T[], pageNumber: 1, pageSize: 24, hasNext: false, similar }]
const books = (n: number, similar = false) => page<BookSummary>(Array.from({ length: n }, (_, id) => ({ id })), similar)
const names = (n: number, similar = false) => page<NamedCount>(Array.from({ length: n }, (_, id) => ({ id })), similar)
const counts = (r: ReturnType<typeof pickResults>) => [r.books.length, r.authors.length, r.series.length, r.similar]

describe('pickResults', () => {
  it('drops similar names next to real matches', () => {
    expect(counts(pickResults(books(2), names(3, true), names(1), false))).toEqual([2, 0, 1, false])
    expect(counts(pickResults(books(5, true), names(1), names(0), false))).toEqual([0, 1, 0, false])
  })

  it('shows similar results when nothing matches', () => {
    expect(counts(pickResults(books(2, true), names(1, true), names(0), false))).toEqual([2, 1, 0, true])
    expect(counts(pickResults(books(2, true), names(0), names(0), true))).toEqual([2, 0, 0, true])
  })

  it('does not suggest names when the filters hide the matching books', () => {
    expect(counts(pickResults(books(0), names(3, true), names(0), true))).toEqual([0, 0, 0, false])
  })

  it('is empty without data or hits', () => {
    expect(counts(pickResults(undefined, undefined, undefined, false))).toEqual([0, 0, 0, false])
    expect(counts(pickResults(books(0), names(0), names(0), false))).toEqual([0, 0, 0, false])
  })
})

describe('languageName', () => {
  it('names languages and leaves unknown codes alone', () => {
    expect(languageName('uk', 'en')).toBe('Ukrainian')
    expect(languageName('de', 'uk')).toBe('Німецька')
    expect(languageName('x_1', 'en')).toBe('x_1')
    expect(languageName('qqq', 'en')).toBe('qqq')
  })
})
