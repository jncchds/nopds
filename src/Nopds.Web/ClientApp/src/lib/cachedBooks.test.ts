import { describe, expect, it } from 'vitest'
import type { BookSummary } from '../api/types'
import { isPersonalList, moved, shownProgress, withStatus } from './cachedBooks'

const book = (id: number, reading?: BookSummary['reading']) =>
  ({ id, libraryId: 1, fileName: 'a.fb2', editions: 1, title: 't', authors: [{ id: 5, name: 'A' }], reading }) as BookSummary

describe('withStatus', () => {
  it('changes the book in lists, shelf items and details, keeping its progress', () => {
    const list = { pages: [{ items: [book(1), book(2, { status: 'reading', progress: 0.4 })] }, { items: [book(3)] }], pageParams: [1, 2] }
    const next = withStatus(list, 2, 'finished')
    expect(next.pages[0].items[1].reading).toEqual({ status: 'finished', progress: 0.4 })
    expect(next.pages[0].items[0]).toBe(list.pages[0].items[0])
    expect(next.pages[1]).toBe(list.pages[1])
    expect(withStatus({ book: book(2), onShelf: true }, 2, 'wantToRead').book.reading).toEqual({ status: 'wantToRead', progress: 0 })
  })

  it('leaves everything else alone, also other things with the same id', () => {
    const data = { items: [{ book: book(1) }], author: { id: 5, name: 'A' }, none: null }
    expect(withStatus(data, 5, 'reading')).toBe(data)
    expect(withStatus(undefined, 5, 'reading')).toBeUndefined()
  })
})

it('knows the lists a status or shelf can change', () => {
  expect(isPersonalList(['shelves', 'covers'])).toBe(true)
  expect(isPersonalList(['shelf', 'all'])).toBe(true)
  expect(isPersonalList(['books', 'reading', 8])).toBe(true)
  expect(isPersonalList(['books', 1, { onShelf: 3 }, 48, 'uk'])).toBe(true)
  expect(isPersonalList(['books', undefined, { news: true }, 48, 'uk'])).toBe(true)
  expect(isPersonalList(['books', 'news', 6])).toBe(true)
  expect(isPersonalList(['books', 1, { sort: 'title' }, 48, 'uk'])).toBe(false)
  expect(isPersonalList(['books', 'recent', undefined, 12])).toBe(false)
})

it('shows progress only while it means something', () => {
  expect(shownProgress(book(1))).toBeUndefined()
  expect(shownProgress(book(1, { status: 'none', progress: 0.005 }))).toBeUndefined()
  expect(shownProgress(book(1, { status: 'reading', progress: 0.4 }))).toBe(0.4)
  expect(shownProgress(book(1, { status: 'finished', progress: 1 }))).toBeUndefined()
  expect(shownProgress(book(1, { status: 'wantToRead', progress: 0.4 }))).toBeUndefined()
})

it('moves a shelf by one place', () => {
  expect(moved([1, 2, 3], 2, -1)).toEqual([1, 3, 2])
  expect(moved([1, 2, 3], 0, 1)).toEqual([2, 1, 3])
  expect(moved([1, 2, 3], 0, -1)).toEqual([1, 2, 3])
})
