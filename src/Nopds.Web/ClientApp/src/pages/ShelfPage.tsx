import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import { useQuery } from '@tanstack/react-query'
import { api } from '../api/client'
import { useBooks } from '../api/hooks'
import type { ReadingStatus } from '../api/types'
import { BookGrid, ViewToggle } from '../components/BookCard'
import { BookFilters, NoFilteredBooks } from '../components/BookFilters'
import { ShelfNameDialog } from '../components/ShelfNameDialog'
import { Empty, ErrorBox, Loading, LoadMore, PageTitle } from '../components/ui'
import { useShelfChange, useShelfError } from '../hooks/useShelves'
import { useBookFilters, useUrlParams } from '../hooks/useUrlParams'

const STATUSES: Record<string, Exclude<ReadingStatus, 'none'>> = { want: 'wantToRead', reading: 'reading', finished: 'finished' }

/** The books with a status (/shelves/want) or on one of the user's shelves (/shelves/12). */
export default function ShelfPage() {
  const { id = '' } = useParams()
  // Another list starts without the selection of this one.
  return STATUSES[id] ? <StatusList key={id} status={STATUSES[id]} /> : <OwnShelf key={id} id={Number(id)} />
}

function StatusList({ status }: { status: Exclude<ReadingStatus, 'none'> }) {
  const { t } = useTranslation()
  return <BookList filter={{ status }} title={t(`status.${status}`)} empty={t(`shelves.no.${status}`)} />
}

function OwnShelf({ id }: { id: number }) {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const message = useShelfError()
  const [renaming, setRenaming] = useState(false)
  const shelf = useQuery({ queryKey: ['shelves', 'name', id], queryFn: () => api<{ id: number; name: string }>(`/shelves/${id}`), retry: false })
  const remove = useShelfChange(async () => {
    await api(`/shelves/${id}`, { method: 'DELETE' })
    navigate('/shelves', { replace: true })
  })
  if (shelf.isLoading) return <Loading />
  if (!shelf.data) return <ErrorBox error={shelf.error} />
  const { name } = shelf.data
  return (
    <>
      <BookList
        filter={{ onShelf: id }}
        title={name}
        empty={t('shelves.emptyHint')}
        actions={
          <>
            <button className="btn-ghost" onClick={() => setRenaming(true)}>{t('shelves.rename')}</button>
            <button className="btn-ghost" disabled={remove.isPending} onClick={() => confirm(t('shelves.confirmDelete', { name })) && remove.mutate(undefined)}>
              {t('common.delete')}
            </button>
            {remove.error && <span role="alert" className="text-sm text-danger">{message(remove.error)}</span>}
          </>
        }
      />
      {renaming && <ShelfNameDialog shelf={shelf.data} onClose={() => setRenaming(false)} />}
    </>
  )
}

function BookList({ filter, title, empty, actions }: {
  filter: { status: ReadingStatus } | { onShelf: number }
  title: string
  empty: string
  actions?: React.ReactNode
}) {
  const { t } = useTranslation()
  const message = useShelfError()
  const [params, update] = useUrlParams()
  const { language, format, active } = useBookFilters()
  const sort = params.get('sort') === 'title' ? 'title' : 'shelf'
  // A shelf holds books of every library, whichever is chosen in the sidebar.
  const q = useBooks({ ...filter, library: undefined, sort, language, format, total: true })
  const [selected, setSelected] = useState<ReadonlySet<number> | null>(null)
  const shelf = 'onShelf' in filter ? filter.onShelf : undefined
  const takeOff = useShelfChange((ids: number[]) => api(`/shelves/${shelf}/books/remove`, { method: 'POST', json: { ids } }))

  const books = q.data?.pages.flatMap((p) => p.items) ?? []
  const total = q.data?.pages[0]?.total
  // Books that left the list meanwhile, or are filtered out, are not removed behind the user's back.
  const chosen = selected ? books.filter((b) => selected.has(b.id)).map((b) => b.id) : []
  const toggle = (id: number) => {
    const next = new Set(chosen)
    if (!next.delete(id)) next.add(id)
    setSelected(next)
  }

  return (
    <>
      <div className="mb-1 text-sm muted"><Link to="/shelves" className="link">{t('nav.shelf')}</Link> /</div>
      <PageTitle actions={<>{total !== undefined && <span className="muted">{t('common.count', { count: total })}</span>}{actions}</>}>{title}</PageTitle>
      {(books.length > 0 || active) && (
        <div className="mb-4 flex flex-wrap items-center gap-2">
          <select
            className="input w-auto"
            aria-label={t('sort.label')}
            value={sort}
            onChange={(e) => update({ sort: e.target.value === 'title' ? 'title' : undefined })}
          >
            <option value="shelf">{t('sort.latest')}</option>
            <option value="title">{t('sort.title')}</option>
          </select>
          <BookFilters />
          <div className="ml-auto flex items-center gap-2">
            {shelf !== undefined && !selected && books.length > 0 && (
              <button className="btn-secondary" onClick={() => setSelected(new Set())}>{t('shelves.select')}</button>
            )}
            <ViewToggle />
          </div>
        </div>
      )}
      {selected && (
        <div className="card sticky top-0 z-20 mb-3 flex flex-wrap items-center gap-2 border-accent px-3.5 py-2">
          <strong className="text-sm" aria-live="polite">{t('shelves.selected', { count: chosen.length })}</strong>
          <button className="btn-ghost text-accent" onClick={() => setSelected(new Set(books.map((b) => b.id)))}>{t('shelves.selectAll')}</button>
          <div className="ml-auto flex gap-2">
            <button
              className="btn-danger"
              disabled={chosen.length === 0 || takeOff.isPending}
              onClick={() => takeOff.mutate(chosen, { onSuccess: () => setSelected(null) })}
            >
              {t('shelves.takeOff')}
            </button>
            <button className="btn-ghost" onClick={() => setSelected(null)}>{t('common.cancel')}</button>
          </div>
          {takeOff.error && <p role="alert" className="w-full text-sm text-danger">{message(takeOff.error)}</p>}
        </div>
      )}
      {q.isLoading ? <Loading /> : q.error ? <ErrorBox error={q.error} /> : books.length === 0 ? (
        active ? <NoFilteredBooks /> : <Empty>{empty}</Empty>
      ) : (
        <>
          <BookGrid books={books} selection={selected ? { ids: new Set(chosen), toggle } : undefined} />
          <LoadMore onVisible={() => q.fetchNextPage()} loading={q.isFetchingNextPage} hasMore={!!q.hasNextPage} />
        </>
      )}
    </>
  )
}
