import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import { useQueryClient } from '@tanstack/react-query'
import clsx from 'clsx'
import { api } from '../api/client'
import type { UnseenNews } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { InfiniteBooks } from '../components/InfiniteBooks'
import { Empty, ErrorBox, Loading, PageTitle } from '../components/ui'
import { useFollowChange, useFollows, useNotices, useUnseen } from '../hooks/useFollows'
import { isPersonalList } from '../lib/cachedBooks'
import { afterSeen, noticeWays, withFresh } from '../lib/follows'
import { displayName } from '../lib/format'

/** New books of the authors and series the user follows, and the list of those. */
export default function Following() {
  const { t } = useTranslation()
  const [params, setParams] = useSearchParams()
  const follows = useFollows()
  const list = params.get('tab') === 'list'
  const tabs = [
    { key: 'new', label: t('follows.newBooks') },
    { key: 'list', label: `${t('follows.list')}${follows.data?.length ? ` (${follows.data.length})` : ''}` },
  ]
  return (
    <>
      <PageTitle subtitle={t('follows.private')}>{t('nav.following')}</PageTitle>
      <div className="mb-6 flex gap-1 border-b border-line" role="tablist">
        {tabs.map(({ key, label }) => (
          <button
            key={key}
            role="tab"
            aria-selected={list === (key === 'list')}
            onClick={() => setParams(key === 'list' ? { tab: 'list' } : {}, { replace: true })}
            className={clsx('-mb-px border-b-2 px-4 py-2 text-sm', list === (key === 'list') ? 'border-accent font-medium' : 'border-transparent muted')}
          >
            {label}
          </button>
        ))}
      </div>
      {follows.error ? <ErrorBox error={follows.error} /> : !follows.data ? <Loading /> : list ? <Follows /> : <News />}
    </>
  )
}

function News() {
  const { t } = useTranslation()
  const { user } = useAuth()
  const qc = useQueryClient()
  const unseen = useUnseen().data
  // Seen as soon as the page is open, but marked as new until the user leaves it.
  const [fresh, setFresh] = useState<ReadonlySet<number>>(new Set())
  if (unseen && withFresh(fresh, unseen.books) !== fresh) setFresh(withFresh(fresh, unseen.books))

  const upTo = unseen?.count ? unseen.upTo : 0
  useEffect(() => {
    if (!upTo) return
    void qc.invalidateQueries({ predicate: (q) => isPersonalList(q.queryKey) })
    api('/follows/seen', { method: 'POST', json: { upTo } })
      .then(() => qc.setQueryData<UnseenNews>(['follows', 'unseen', user?.id], (data) => afterSeen(data, upTo)))
      .catch(() => { /* The count stays, and the next visit tries again. */ })
  }, [upTo, qc, user?.id])

  return (
    <InfiniteBooks
      filter={{ news: true, sort: 'shelf', library: undefined }}
      fresh={fresh}
      empty={<Empty>{t('follows.noNews')}</Empty>}
    />
  )
}

function Follows() {
  const { t } = useTranslation()
  const follows = useFollows().data ?? []
  const change = useFollowChange()
  const ways = noticeWays(useNotices().data)
  if (follows.length === 0) return <Empty>{t('follows.none')}</Empty>
  return (
    <>
      {change.error && <p role="alert" className="mb-3 text-sm text-danger">{change.error.message}</p>}
      <ul className="space-y-2">
        {follows.map((f) => {
          const name = f.kind === 'author' ? displayName(f.name) : f.name
          return (
            <li key={f.id} className="card flex items-center gap-3 px-3.5 py-2.5">
              <span role="img" aria-label={t(f.kind === 'author' ? 'follows.author' : 'follows.series')}>{f.kind === 'author' ? '👤' : '📚'}</span>
              <div className="min-w-0 flex-1">
                {f.target ? (
                  <Link to={`/${f.kind === 'author' ? 'authors' : 'series'}/${f.target}`} className="font-semibold break-words hover:text-accent">{name}</Link>
                ) : (
                  <span className="font-semibold break-words">{name}</span>
                )}
                <div className="text-xs muted">{f.books > 0 ? t('common.count', { count: f.books }) : t('follows.noBooks')}</div>
              </div>
              <button
                type="button"
                className="btn-secondary shrink-0"
                aria-label={t('follows.unfollowName', { name })}
                disabled={change.isPending}
                onClick={() => change.mutate({ id: f.id })}
              >
                {t('follows.unfollow')}
              </button>
            </li>
          )
        })}
      </ul>
      {ways && <p className="mt-4 text-sm muted">{t('follows.told')} <Link to="/settings#notices" className="link">{t(`follows.by.${ways}`)}</Link></p>}
    </>
  )
}
