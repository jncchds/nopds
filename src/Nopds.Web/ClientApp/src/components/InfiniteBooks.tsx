import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { useBooks, type BookFilter } from '../api/hooks'
import { BookGrid, ViewToggle } from './BookCard'
import { Empty, ErrorBox, Loading, LoadMore } from './ui'

/** Infinite-scrolling cover grid for any book filter. */
export function InfiniteBooks({ filter, enabled = true, empty, fresh }: { filter: BookFilter; enabled?: boolean; empty?: ReactNode; /** Books marked as new. */ fresh?: ReadonlySet<number> }) {
  const { t } = useTranslation()
  const q = useBooks(filter, enabled)
  if (q.isLoading) return <Loading />
  if (q.error) return <ErrorBox error={q.error} />
  const books = q.data?.pages.flatMap((p) => p.items) ?? []
  if (books.length === 0) return empty ?? <Empty>{t('common.noBooks')}</Empty>
  return (
    <>
      <div className="mb-3 flex justify-end"><ViewToggle /></div>
      <BookGrid books={books} fresh={fresh} />
      <LoadMore onVisible={() => q.fetchNextPage()} loading={q.isFetchingNextPage} hasMore={!!q.hasNextPage} />
    </>
  )
}
