import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useTranslation } from 'react-i18next'
import { api, ApiError } from '../api/client'
import type { BookSummary, Page, ReadingStatus, ShelfOverview } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { isPersonalList, withStatus } from '../lib/cachedBooks'

/** The user's statuses, history and shelves with their last covers. */
export function useShelves() {
  return useQuery({ queryKey: ['shelves', 'covers'], queryFn: () => api<ShelfOverview>('/shelves', { query: { covers: true } }) })
}

/** The user's shelves and which of them hold the book. */
export function useShelvesOf(book: number) {
  return useQuery({ queryKey: ['shelves', 'of', book], queryFn: () => api<ShelfOverview>('/shelves', { query: { book } }) })
}

/** Books being read, the last opened first. */
export function useReadingNow() {
  const { user } = useAuth()
  return useQuery({
    queryKey: ['books', 'reading', user?.id],
    queryFn: () => api<Page<BookSummary>>('/books', { query: { status: 'reading', sort: 'shelf', pageSize: 8 } }),
    enabled: !!user,
    staleTime: 60_000,
  })
}

/** Sets a book's status; lists that only show it are updated in place instead of being loaded again. */
export function useSetStatus(book: number) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (status: ReadingStatus) => api(`/books/${book}/status`, { method: 'PUT', json: { status } }),
    onSuccess: (_, status) => {
      qc.setQueriesData({}, (data: unknown) => withStatus(data, book, status))
      return qc.invalidateQueries({ predicate: (q) => isPersonalList(q.queryKey) })
    },
  })
}

/** A change to shelves: `run` calls the API, then everything that shows shelves is loaded again, also after a refusal. */
export function useShelfChange<T>(run: (input: T) => Promise<unknown>) {
  const qc = useQueryClient()
  return useMutation({ mutationFn: run, onSettled: () => qc.invalidateQueries({ predicate: (q) => isPersonalList(q.queryKey) }) })
}

/** Why a change to shelves was refused, in the user's language. */
export function useShelfError() {
  const { t } = useTranslation()
  return (error: unknown) => {
    const code = error instanceof ApiError ? (error.body as { code?: string } | undefined)?.code : undefined
    if (code === 'nameTaken' || code === 'nameInvalid' || code === 'tooManyShelves' || code === 'shelfFull') return t(`shelves.errors.${code}`)
    return error instanceof Error ? error.message : String(error)
  }
}
