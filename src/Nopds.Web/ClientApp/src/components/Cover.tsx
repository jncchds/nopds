import { useState } from 'react'
import clsx from 'clsx'
import { useMediaBase } from '../auth/AuthContext'
import type { BookSummary } from '../api/types'

/** Book cover (lazy, cached by the browser/service worker) with a generated placeholder. */
export function Cover({ book, size = 'thumb', className, compact, labelled, src }: {
  book: Pick<BookSummary, 'id' | 'title' | 'cover' | 'coverVersion' | 'format' | 'authors'>
  size?: 'thumb' | 'cover'
  className?: string
  compact?: boolean
  /** Labels lie over the top of the cover; the placeholder's title starts below them. */
  labelled?: boolean
  /** Another image than the book's current cover; null for the placeholder. */
  src?: string | null
}) {
  const base = useMediaBase()
  // The version makes a changed cover another URL: browsers keep covers for a week.
  const url = src !== undefined ? src : book.cover === 'none' ? null : `${base}/${size}/${book.id}${book.coverVersion ? `?v=${book.coverVersion}` : ''}`
  const [broken, setBroken] = useState<string | null>(null)
  const failed = url === null || broken === url
  const hue = hash(book.title) % 360
  return (
    <div className={clsx('relative aspect-[2/3] overflow-hidden rounded-md bg-accent-faint shadow-sm', className)}>
      {!failed && (
        <img
          src={url}
          alt=""
          loading="lazy"
          decoding="async"
          className="h-full w-full object-cover"
          onError={() => setBroken(url)}
        />
      )}
      {failed && compact && (
        <div
          className="flex h-full w-full flex-col items-center justify-center gap-1 text-white"
          style={{ background: `linear-gradient(160deg, hsl(${hue} 35% 38%), hsl(${(hue + 40) % 360} 40% 22%))` }}
        >
          <span className="text-lg font-bold">{initials(book.title)}</span>
          <span className="text-[9px] tracking-wide uppercase opacity-80">{book.format}</span>
        </div>
      )}
      {failed && !compact && (
        <div
          className={clsx('flex h-full w-full flex-col justify-between p-2.5 text-white', labelled && 'pt-8')}
          style={{ background: `linear-gradient(160deg, hsl(${hue} 35% 38%), hsl(${(hue + 40) % 360} 40% 22%))` }}
        >
          <span className="line-clamp-5 text-sm leading-snug font-semibold">{book.title}</span>
          <span className="flex items-end justify-between gap-1 text-[10px] uppercase tracking-wide opacity-80">
            <span className="line-clamp-2">{book.authors[0]?.name}</span>
            <span>{book.format}</span>
          </span>
        </div>
      )}
    </div>
  )
}

function initials(title: string) {
  const words = title.split(/\s+/).filter((w) => /\p{L}|\d/u.test(w[0] ?? ''))
  return (words.length > 1 ? words[0][0] + words[1][0] : title.slice(0, 2)).toUpperCase()
}

function hash(s: string) {
  let h = 0
  for (let i = 0; i < s.length; i++) h = (h * 31 + s.charCodeAt(i)) | 0
  return Math.abs(h)
}
