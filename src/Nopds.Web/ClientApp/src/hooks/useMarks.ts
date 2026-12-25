import { useCallback, useMemo } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../api/client'
import type { BookMark, MarkColor, NewMark } from '../api/types'
import { useAuth } from '../auth/AuthContext'

const byPlace = (a: BookMark, b: BookMark) => a.progress - b.progress || a.id - b.id
const NONE: BookMark[] = []

/** The user's bookmarks and highlights in one book, in the order of the book. */
export function useMarks(bookId: number) {
  const { user } = useAuth()
  const qc = useQueryClient()
  const key = useMemo(() => ['marks', user?.id, bookId], [user?.id, bookId])
  const path = `/books/${bookId}/marks`
  const query = useQuery({ queryKey: key, queryFn: () => api<BookMark[]>(path), enabled: !!user, staleTime: 0 })

  const change = useCallback(async (edit: (marks: BookMark[]) => BookMark[]) => {
    // A list under way could bring back the state before this change.
    await qc.cancelQueries({ queryKey: key })
    qc.setQueryData<BookMark[]>(key, (marks) => edit(marks ?? []).sort(byPlace))
  }, [qc, key])

  const add = useCallback(async (mark: NewMark) => {
    const saved = await api<BookMark>(path, { method: 'POST', json: mark })
    await change((marks) => [...marks.filter((m) => m.id !== saved.id), saved])
    return saved
  }, [path, change])

  const edit = useCallback(async (id: number, values: { color?: MarkColor; note?: string }) => {
    const saved = await api<BookMark>(`${path}/${id}`, { method: 'PUT', json: values })
    await change((marks) => marks.map((m) => (m.id === id ? saved : m)))
  }, [path, change])

  const remove = useCallback(async (id: number) => {
    await api(`${path}/${id}`, { method: 'DELETE' }).catch((e: { status?: number }) => {
      // Already deleted on another device.
      if (e.status !== 404) throw e
    })
    await change((marks) => marks.filter((m) => m.id !== id))
  }, [path, change])

  return { enabled: !!user, marks: query.data ?? NONE, loaded: query.isSuccess, add, edit, remove }
}
