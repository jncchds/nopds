import { describe, expect, it } from 'vitest'
import type { Follow } from '../api/types'
import { afterSeen, followOf, mailCode, noticeWays, withFresh } from './follows'

const follows: Follow[] = [
  { id: 1, kind: 'author', name: 'A', target: 5, books: 2 },
  { id: 2, kind: 'series', name: 'S', target: 5, books: 1 },
  { id: 3, kind: 'author', name: 'Gone', books: 0 },
]

it('tells an author from a series with the same id', () => {
  expect(followOf(follows, 'author', 5)?.id).toBe(1)
  expect(followOf(follows, 'series', 5)?.id).toBe(2)
  expect(followOf(follows, 'author', 6)).toBeUndefined()
  expect(followOf(undefined, 'author', 5)).toBeUndefined()
})

describe('seen news', () => {
  it('clears the count, but not of news that came meanwhile', () => {
    expect(afterSeen({ count: 3, upTo: 10, books: [1, 2, 3] }, 10)).toEqual({ count: 0, upTo: 10, books: [] })
    const newer = { count: 1, upTo: 12, books: [4] }
    expect(afterSeen(newer, 10)).toBe(newer)
    expect(afterSeen(undefined, 10)).toBeUndefined()
  })

  it('keeps books marked as new for the whole visit', () => {
    const first = withFresh(new Set(), [1, 2])
    expect([...first]).toEqual([1, 2])
    expect(withFresh(first, [])).toBe(first)
    expect(withFresh(first, [2])).toBe(first)
    expect([...withFresh(first, [3])]).toEqual([1, 2, 3])
  })
})

it('reads a code with spaces', () => {
  expect(mailCode(' 418 205\n')).toBe('418205')
  expect(mailCode('41820')).toBeUndefined()
  expect(mailCode('4182051')).toBeUndefined()
})

it('names only the ways the server offers', () => {
  const telegram = { on: false, linked: false, blocked: false }
  expect(noticeWays({ telegram, mail: { on: false } })).toBe('both')
  expect(noticeWays({ telegram })).toBe('telegram')
  expect(noticeWays({ mail: { on: true } })).toBe('mail')
  expect(noticeWays({})).toBeUndefined()
  expect(noticeWays(undefined)).toBeUndefined()
})
