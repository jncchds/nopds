import type { Progress } from '../api/types'
import type { ReaderPosition } from './progressSaver'

/** Saved for a PDF: the page number, for the web and for KOReader alike. */
export function pdfPosition(page: number, pages: number): ReaderPosition {
  return { location: String(page), progress: page / pages, finished: page === pages, koreaderPosition: String(page) }
}

/** The page a saved position means in a document of `pages` pages; page 1 without one. */
export function pdfPage(progress: Pick<Progress, 'location' | 'koreaderPosition' | 'progress'> | undefined, pages: number): number {
  const saved = progress?.location ?? progress?.koreaderPosition
  const page = /^[1-9]\d{0,8}$/.test(saved ?? '') ? Number(saved) : Math.round((progress?.progress ?? 0) * pages)
  return Math.min(pages, Math.max(1, page))
}

interface Point { x: number; y: number; time: number }

/** The page turn a finger asks for: quick, long enough and clearly sideways. */
export function swipeTurn(from: Point, to: Point): 'left' | 'right' | undefined {
  const dx = to.x - from.x
  const dy = to.y - from.y
  if (Math.abs(dx) < 50 || Math.abs(dx) < Math.abs(dy) * 2 || to.time - from.time > 700) return undefined
  return dx < 0 ? 'right' : 'left'
}
