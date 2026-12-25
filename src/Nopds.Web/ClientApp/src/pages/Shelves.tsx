import { useCallback, useRef, useState, type ReactNode } from 'react'
import { Link } from 'react-router'
import { useTranslation } from 'react-i18next'
import { Ellipsis, Plus } from 'lucide-react'
import { api } from '../api/client'
import type { BookListInfo, ShelfInfo } from '../api/types'
import { Cover } from '../components/Cover'
import { ShelfNameDialog } from '../components/ShelfNameDialog'
import { ErrorBox, Loading, PageTitle } from '../components/ui'
import { useDismiss } from '../hooks/useDismiss'
import { useShelfChange, useShelfError, useShelves } from '../hooks/useShelves'
import { moved } from '../lib/cachedBooks'

/** The user's statuses, the history of opened books and their own shelves. */
export default function Shelves() {
  const { t } = useTranslation()
  const lists = useShelves()
  const message = useShelfError()
  /** The shelf being renamed, or a new one. */
  const [naming, setNaming] = useState<ShelfInfo | 'new' | null>(null)
  const order = useShelfChange((ids: number[]) => api('/shelves/order', { method: 'PUT', json: { ids } }))
  const remove = useShelfChange((id: number) => api(`/shelves/${id}`, { method: 'DELETE' }))

  if (lists.isLoading) return <Loading />
  if (!lists.data) return <ErrorBox error={lists.error} />
  const { statuses, history, shelves } = lists.data
  const ids = shelves.map((s) => s.id)
  const failed = order.error ?? remove.error

  return (
    <>
      <PageTitle
        subtitle={t('shelves.private')}
        actions={<button className="btn-secondary" onClick={() => setNaming('new')}><Plus className="h-4 w-4" /> {t('shelves.create')}</button>}
      >
        {t('nav.shelf')}
      </PageTitle>
      <div className="grid grid-cols-[repeat(auto-fill,minmax(min(14rem,100%),1fr))] gap-3">
        <Tile to="/shelves/want" name={t('status.wantToRead')} list={statuses.wantToRead} />
        <Tile to="/shelves/reading" name={t('status.reading')} list={statuses.reading} />
        <Tile to="/shelves/finished" name={t('status.finished')} list={statuses.finished} />
        <Tile to="/shelf" name={t('shelf.title')} list={history} hint={t('shelf.hint')} />
      </div>
      <h2 className="mt-8 mb-3 text-lg font-semibold">{t('shelves.own')}</h2>
      {failed && <p role="alert" className="mb-3 text-sm text-danger">{message(failed)}</p>}
      {shelves.length === 0 && <p className="muted">{t('shelves.noneYet')}</p>}
      <div className="grid grid-cols-[repeat(auto-fill,minmax(min(17rem,100%),1fr))] gap-3">
        {shelves.map((s, i) => (
          <Tile key={s.id} to={`/shelves/${s.id}`} name={s.name} list={s}>
            <ShelfMenu
              name={s.name}
              onRename={() => setNaming(s)}
              onUp={i > 0 ? () => order.mutate(moved(ids, i, -1)) : undefined}
              onDown={i < ids.length - 1 ? () => order.mutate(moved(ids, i, 1)) : undefined}
              onDelete={() => confirm(t('shelves.confirmDelete', { name: s.name })) && remove.mutate(s.id)}
            />
          </Tile>
        ))}
      </div>
      {naming && <ShelfNameDialog shelf={naming === 'new' ? undefined : naming} onClose={() => setNaming(null)} />}
    </>
  )
}

function Tile({ to, name, list, hint, children }: { to: string; name: string; list: BookListInfo; hint?: string; children?: ReactNode }) {
  const { t } = useTranslation()
  return (
    <div className="card relative flex items-center transition-colors hover:border-accent">
      <Link to={to} className="flex min-w-0 flex-1 items-center gap-3.5 rounded-[10px] px-3 py-3.5">
        <div className="relative h-[4.5rem] w-[5.75rem] shrink-0" aria-hidden>
          {list.covers.length === 0 && <div className="h-full w-12 rounded-md border border-dashed border-line" />}
          {list.covers.map((c, i) => (
            <div key={c.id} className="absolute top-0 w-12" style={{ left: `${i * 1.375}rem`, zIndex: 3 - i, filter: `brightness(${1 - i * 0.12})` }}>
              <Cover book={{ ...c, authors: [] }} compact />
            </div>
          ))}
        </div>
        <div className="min-w-0 flex-1">
          <div className="line-clamp-2 font-semibold break-words">{name}</div>
          <div className="text-sm muted">{hint ?? (list.books === 0 ? t('shelves.empty') : t('common.count', { count: list.books }))}</div>
        </div>
      </Link>
      {children}
    </div>
  )
}

function ShelfMenu({ name, onRename, onUp, onDown, onDelete }: { name: string; onRename: () => void; onUp?: () => void; onDown?: () => void; onDelete: () => void }) {
  const { t } = useTranslation()
  const [open, setOpen] = useState(false)
  const ref = useRef<HTMLDivElement>(null)
  const button = useRef<HTMLButtonElement>(null)
  const close = useCallback((byKey: boolean) => {
    setOpen(false)
    if (byKey) button.current?.focus()
  }, [])
  useDismiss(ref, open, close)
  const item = (label: string, run: (() => void) | undefined, danger = false) => (
    <button
      type="button"
      disabled={!run}
      onClick={() => {
        setOpen(false)
        run?.()
      }}
      className={`block w-full px-3.5 py-1.5 text-left text-sm hover:bg-accent-faint disabled:opacity-40 ${danger ? 'text-danger' : ''}`}
    >
      {label}
    </button>
  )
  return (
    <div
      ref={ref}
      className="relative self-start p-1.5"
      onBlur={(e) => e.relatedTarget && !ref.current?.contains(e.relatedTarget) && setOpen(false)}
    >
      <button ref={button} type="button" className="btn-ghost px-1.5 py-1" aria-expanded={open} aria-label={t('shelves.actions', { name })} onClick={() => setOpen((v) => !v)}>
        <Ellipsis className="h-4 w-4" />
      </button>
      {open && (
        <div className="card absolute top-full right-1.5 z-30 min-w-44 py-1 shadow-lg">
          {item(t('shelves.rename'), onRename)}
          {item(t('shelves.moveUp'), onUp)}
          {item(t('shelves.moveDown'), onDown)}
          <div className="my-1 h-px bg-line" />
          {item(t('shelves.delete'), onDelete, true)}
        </div>
      )}
    </div>
  )
}
