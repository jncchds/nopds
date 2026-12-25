import type { Follow, FollowKind, Notices, UnseenNews } from '../api/types'

/** The follow of an author or series, if any. */
export const followOf = (follows: Follow[] | undefined, kind: FollowKind, target: number): Follow | undefined =>
  follows?.find((f) => f.kind === kind && f.target === target)

/** What stays unseen after the user saw everything up to `upTo`; news that came meanwhile are kept until the server is asked again. */
export function afterSeen(unseen: UnseenNews | undefined, upTo: number): UnseenNews | undefined {
  return unseen && unseen.upTo <= upTo ? { count: 0, upTo: unseen.upTo, books: [] } : unseen
}

/** The books marked as new during this visit: those of before and the ones just found. The same set when nothing is added. */
export function withFresh(fresh: ReadonlySet<number>, books: readonly number[]): ReadonlySet<number> {
  return books.every((b) => fresh.has(b)) ? fresh : new Set([...fresh, ...books])
}

/** Six digits, as typed or pasted with spaces; undefined while there are fewer or more. */
export function mailCode(typed: string): string | undefined {
  const digits = typed.replace(/\D/g, '')
  return digits.length === 6 ? digits : undefined
}

/** The ways the server offers to tell about new books; undefined for none, so nothing speaks of mail while it is off. */
export function noticeWays(notices: Notices | undefined): 'both' | 'telegram' | 'mail' | undefined {
  if (notices?.telegram) return notices.mail ? 'both' : 'telegram'
  return notices?.mail ? 'mail' : undefined
}
