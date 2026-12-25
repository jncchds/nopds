import { useSearchParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import clsx from 'clsx'
import { useBooks, useNames } from '../api/hooks'
import { BookGrid, ViewToggle } from '../components/BookCard'
import { BookFilters, NoFilteredBooks } from '../components/BookFilters'
import { Empty, ErrorBox, Loading, LoadMore, PageTitle } from '../components/ui'
import { useBookFilters } from '../hooks/useUrlParams'
import { pickResults } from '../lib/searchResults'
import { NameList } from './Names'

export default function Search() {
  const { t } = useTranslation()
  const [params] = useSearchParams()
  const { language, format, active } = useBookFilters()
  const q = (params.get('q') ?? '').trim()
  const enabled = q.length > 0
  const books = useBooks({ q, match: 'contains', language, format, total: true }, enabled, 24)
  const authors = useNames('authors', { q, match: 'contains' }, enabled)
  const series = useNames('series', { q, match: 'contains' }, enabled)

  if (!enabled) return <Empty>{t('search.hint')}</Empty>
  const loading = books.isLoading || authors.isLoading || series.isLoading
  const error = books.error ?? authors.error ?? series.error
  const found = pickResults(books.data?.pages, authors.data?.pages, series.data?.pages, active)
  const showBooks = !loading && !error && (found.books.length > 0 || active)
  const total = books.data?.pages[0]?.total

  return (
    <>
      <PageTitle>{t('search.results', { q })}</PageTitle>
      {loading && <Loading />}
      {error && <ErrorBox error={error} />}
      {!loading && !error && (
        // Results of the previous search stay visible, dimmed, until the new ones arrive.
        <div className={clsx('transition-opacity', (books.isPlaceholderData || authors.isPlaceholderData || series.isPlaceholderData) && 'opacity-50')}>
          {found.similar && <p className="card mb-6 px-4 py-3 text-sm" role="status">{t('search.similar')}</p>}
          {found.authors.length + found.series.length === 0 && !showBooks && <Empty />}
          {found.authors.length > 0 && (
            <section className="mb-8">
              <h2 className="mb-2 text-lg font-semibold">{t('nav.authors')}</h2>
              <NameList kind="authors" items={found.authors.slice(0, 30)} />
            </section>
          )}
          {found.series.length > 0 && (
            <section className="mb-8">
              <h2 className="mb-2 text-lg font-semibold">{t('nav.series')}</h2>
              <NameList kind="series" items={found.series.slice(0, 30)} />
            </section>
          )}
          {showBooks && (
            <section>
              <div className="mb-4 flex flex-wrap items-center gap-2">
                <h2 className="mr-1 text-lg font-semibold">{t('nav.books')}</h2>
                {!found.similar && total !== undefined && total > 0 && <span className="mr-1 text-sm muted">{t('common.count', { count: total })}</span>}
                <BookFilters />
                {found.books.length > 0 && <div className="ml-auto"><ViewToggle /></div>}
              </div>
              {found.books.length > 0 ? <BookGrid books={found.books} /> : <NoFilteredBooks />}
              <LoadMore onVisible={() => books.fetchNextPage()} loading={books.isFetchingNextPage} hasMore={!!books.hasNextPage} />
            </section>
          )}
        </div>
      )}
    </>
  )
}
