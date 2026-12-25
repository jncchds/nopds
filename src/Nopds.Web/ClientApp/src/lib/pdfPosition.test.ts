import { expect, it } from 'vitest'
import { pdfPage, pdfPosition, swipeTurn } from './pdfPosition'

it('saves the page for the web and KOReader', () => {
  expect(pdfPosition(5, 20)).toEqual({ location: '5', progress: 0.25, finished: false, koreaderPosition: '5' })
  // One page before the end of a long book is not the end.
  expect(pdfPosition(999, 1000).finished).toBe(false)
  expect(pdfPosition(1000, 1000)).toMatchObject({ progress: 1, finished: true })
})

it('opens at the saved page, wherever it came from', () => {
  expect(pdfPage(undefined, 20)).toBe(1)
  expect(pdfPage({ location: '7', progress: 0.35 }, 20)).toBe(7)
  expect(pdfPage({ koreaderPosition: '12', progress: 0.6 }, 20)).toBe(12)
})

it('falls back to the percentage and stays inside the document', () => {
  expect(pdfPage({ progress: 0.5 }, 20)).toBe(10)
  expect(pdfPage({ koreaderPosition: '/body/DocFragment[3]/body', progress: 0.25 }, 20)).toBe(5)
  expect(pdfPage({ location: '0', progress: 0 }, 20)).toBe(1)
  // The file was replaced by a shorter one.
  expect(pdfPage({ location: '300', progress: 0.9 }, 20)).toBe(20)
})

it('returns to the page it saved', () => {
  for (const pages of [1, 3, 240, 1999]) {
    for (let page = 1; page <= pages; page++) {
      const { location, koreaderPosition, progress } = pdfPosition(page, pages)
      expect(pdfPage({ location, progress }, pages)).toBe(page)
      expect(pdfPage({ koreaderPosition, progress }, pages)).toBe(page)
      expect(pdfPage({ progress }, pages)).toBe(page)
    }
  }
})

it('takes only quick sideways swipes as page turns', () => {
  const from = { x: 200, y: 200, time: 0 }
  expect(swipeTurn(from, { x: 80, y: 210, time: 200 })).toBe('right')
  expect(swipeTurn(from, { x: 320, y: 190, time: 200 })).toBe('left')
  expect(swipeTurn(from, { x: 180, y: 200, time: 100 })).toBeUndefined()
  expect(swipeTurn(from, { x: 100, y: 300, time: 200 })).toBeUndefined()
  expect(swipeTurn(from, { x: 80, y: 200, time: 1500 })).toBeUndefined()
})
