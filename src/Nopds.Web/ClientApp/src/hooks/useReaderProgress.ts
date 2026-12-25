import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { api, ApiError } from '../api/client'
import type { Progress } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { ProgressSaver, type ReaderPosition } from '../lib/progressSaver'

/** The saved position of an open book: loading it, saving where the reader moves, and noticing other readers. */
export function useReaderProgress(bookId: number) {
  const { user } = useAuth()
  const qc = useQueryClient()
  const saver = useRef<ProgressSaver | null>(null)
  /** Another reader has moved on to this position; nothing is saved until the user chooses. */
  const [elsewhere, setElsewhere] = useState<Progress | null>(null)
  const signedIn = !!user

  const load = useCallback(
    async () => (signedIn ? api<Progress | undefined>(`/progress/${bookId}`).catch(() => undefined) : undefined),
    [bookId, signedIn],
  )

  /** Starts saving for a book that was opened at `progress`; returns what to call when the user moves. */
  const start = useCallback((progress: Progress | undefined): ((position: ReaderPosition) => void) => {
    if (!signedIn) return () => {}
    const s = new ProgressSaver({
      base: progress?.updatedAt,
      send: async (json, closing) => {
        try {
          return { saved: true, current: await api<Progress>(`/progress/${bookId}`, { method: 'PUT', json, keepalive: closing }) }
        } catch (e) {
          if (!(e instanceof ApiError)) throw e
          if (e.status === 409) return { saved: false, current: e.body as Progress }
          throw Object.assign(e, { retry: e.status >= 500 })
        }
      },
      onConflict: setElsewhere,
    })
    saver.current = s
    return (position) => s.moved(position)
  }, [bookId, signedIn])

  /** The book closes: saves what is pending. */
  const stop = useCallback(() => {
    const closing = saver.current?.flush(true)
    saver.current = null
    setElsewhere(null)
    void closing?.then(() => {
      // Reading may have changed the book's status, which most lists show.
      for (const key of ['shelf', 'shelves', 'books', 'book']) void qc.invalidateQueries({ queryKey: [key] })
    })
  }, [qc])

  const accept = useCallback(() => {
    saver.current?.accept()
    setElsewhere(null)
  }, [])

  const keep = useCallback(() => {
    void saver.current?.keep()
    setElsewhere(null)
  }, [])

  // The tab may never come back once hidden, and closing it does not unmount the page.
  useEffect(() => {
    const flush = () => void saver.current?.flush(true)
    const onVisibility = () => document.visibilityState === 'hidden' && flush()
    document.addEventListener('visibilitychange', onVisibility)
    window.addEventListener('pagehide', flush)
    return () => {
      document.removeEventListener('visibilitychange', onVisibility)
      window.removeEventListener('pagehide', flush)
    }
  }, [])

  return useMemo(() => ({ load, start, stop, accept, keep, elsewhere }), [load, start, stop, accept, keep, elsewhere])
}
