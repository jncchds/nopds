import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../api/client'
import type { BookSummary, Follow, FollowKind, Notices, Page, UnseenNews, User } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { isPersonalList } from '../lib/cachedBooks'

/** The authors and series the user follows. */
export function useFollows() {
  const { user } = useAuth()
  return useQuery({ queryKey: ['follows', 'list', user?.id], queryFn: () => api<Follow[]>('/follows'), enabled: !!user })
}

/** New books the user has not seen. The server looks for them after scans, so ask again now and then. */
export function useUnseen() {
  const { user } = useAuth()
  return useQuery({
    queryKey: ['follows', 'unseen', user?.id],
    queryFn: () => api<UnseenNews>('/follows/unseen'),
    enabled: !!user,
    staleTime: 60_000,
    refetchInterval: 120_000,
    refetchOnWindowFocus: true,
  })
}

/** The last new books, for the home page. */
export function useLatestNews(enabled: boolean) {
  const upTo = useUnseen().data?.upTo
  return useQuery({
    queryKey: ['books', 'news', upTo],
    queryFn: () => api<Page<BookSummary>>('/books', { query: { news: true, sort: 'shelf', pageSize: 6 } }),
    enabled,
  })
}

/** The Telegram account can be linked and unlinked while the settings are open. */
export const noticesKey = (user: User | null | undefined) => ['notices', user?.id, user?.telegramLinked]

/** How the user is told about new books. */
export function useNotices() {
  const { user } = useAuth()
  return useQuery({ queryKey: noticesKey(user), queryFn: () => api<Notices>('/me/notices'), enabled: !!user, staleTime: 0 })
}

/** Follows with `target`, ends a follow with `id`. */
export function useFollowChange() {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (change: { kind: FollowKind; target: number } | { id: number }) =>
      'id' in change ? api(`/follows/${change.id}`, { method: 'DELETE' }) : api('/follows', { method: 'POST', json: { kind: change.kind, id: change.target } }),
    onSettled: () => Promise.all([
      qc.invalidateQueries({ queryKey: ['follows'] }),
      qc.invalidateQueries({ predicate: (q) => isPersonalList(q.queryKey) }),
    ]),
  })
}
