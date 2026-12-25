import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import type { SearchHit, SearchState } from '../lib/bookSearch'

export interface BookSearch<P> {
  state: SearchState<P> | null
  /** Index of the match the reader went to; -1 before that. */
  current: number
  search: (query: string) => void
  stop: () => void
  clear: () => void
  pick: (index: number) => void
  /** Goes to the next or previous match; false when there is none. */
  step: (by: 1 | -1) => boolean
}

/**
 * The search in an open book. `find` searches and reports until `signal` stops it; `show` goes to a match, and is called
 * without one when the search closes.
 */
export function useBookSearch<P>(
  find: (query: string, signal: AbortSignal, onChange: (state: SearchState<P>) => void) => Promise<void>,
  show: (hit: SearchHit<P> | undefined) => void,
): BookSearch<P> {
  const [state, setState] = useState<SearchState<P> | null>(null)
  const [current, setCurrent] = useState(-1)
  const running = useRef<AbortController | null>(null)
  const latest = useRef({ state, current, show })
  useEffect(() => { latest.current = { state, current, show } })
  useEffect(() => () => running.current?.abort(), [])

  const search = useCallback((query: string) => {
    running.current?.abort()
    const closed = new AbortController()
    running.current = closed
    setCurrent(-1)
    latest.current.show(undefined)
    setState({ query, hits: [], progress: 0, running: true, limited: false })
    void find(query, closed.signal, (s) => !closed.signal.aborted && setState(s))
  }, [find])

  const stop = useCallback(() => {
    running.current?.abort()
    setState((s) => s && { ...s, running: false })
  }, [])

  const clear = useCallback(() => {
    running.current?.abort()
    setState(null)
    setCurrent(-1)
    latest.current.show(undefined)
  }, [])

  const pick = useCallback((index: number) => {
    const hit = latest.current.state?.hits[index]
    if (!hit) return
    setCurrent(index)
    latest.current.show(hit)
  }, [])

  const step = useCallback((by: 1 | -1) => {
    const { state: s, current: at } = latest.current
    if (!s?.hits.length) return false
    const count = s.hits.length
    pick(at < 0 ? (by > 0 ? 0 : count - 1) : (at + by + count) % count)
    return true
  }, [pick])

  return useMemo(() => ({ state, current, search, stop, clear, pick, step }), [state, current, search, stop, clear, pick, step])
}
