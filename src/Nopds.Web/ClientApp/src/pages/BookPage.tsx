import { useState } from 'react'
import { Link, useParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { BookOpenText, Lock, LockOpen, Pencil } from 'lucide-react'
import { useBook, useEditions } from '../api/hooks'
import { api } from '../api/client'
import { useAuth } from '../auth/AuthContext'
import { Cover } from '../components/Cover'
import { BookGrid } from '../components/BookCard'
import { DownloadButton } from '../components/DownloadButton'
import { SendButton, SendStatus } from '../components/SendBook'
import { StatusControl } from '../components/StatusControl'
import { ErrorBox, Loading } from '../components/ui'
import { useReadable } from '../hooks/useReadable'
import { useSendBook } from '../hooks/useSendBook'
import { displayName, formatDate, formatSize } from '../lib/format'

export default function BookPage() {
  const { id } = useParams()
  // A new page for each book: what was sent or unfolded belongs to one of them.
  return <BookView key={id} bookId={Number(id)} />
}

function BookView({ bookId }: { bookId: number }) {
  const { t, i18n } = useTranslation()
  const { user } = useAuth()
  const readable = useReadable()
  const q = useBook(bookId)
  const [showEditions, setShowEditions] = useState(false)
  const sending = useSendBook(bookId, !!q.data?.sendAs)
  const editions = useEditions(bookId, showEditions)
  const qc = useQueryClient()
  const forget = useMutation({
    mutationFn: () => api(`/shelf/${bookId}`, { method: 'DELETE' }),
    onSuccess: () => {
      for (const key of ['shelf', 'shelves', 'books', 'book']) void qc.invalidateQueries({ queryKey: [key] })
    },
  })
  const privacy = useMutation({
    mutationFn: ({ upload, isPrivate }: { upload: number; isPrivate: boolean }) => api(`/uploads/${upload}`, { method: 'PUT', json: { isPrivate } }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['book', bookId] })
      qc.invalidateQueries({ queryKey: ['books'] })
      qc.invalidateQueries({ queryKey: ['uploads'] })
    },
  })

  if (q.isLoading) return <Loading />
  if (q.error) return <ErrorBox error={q.error} />
  const { book, convertTargets, onShelf, canEdit, sendAs } = q.data!

  const info: [string, string | undefined][] = [
    [t('book.format'), book.format.toUpperCase()],
    [t('book.size'), formatSize(book.fileSize)],
    [t('book.language'), book.lang],
    [t('book.date'), book.docDate],
    [t('book.added'), formatDate(book.registeredAt, i18n.language)],
    [t('book.file'), book.fileName],
    [t('book.uploadedBy'), book.upload?.uploadedBy],
  ]
  const upload = book.upload
  const canChangePrivacy = !!upload && (upload.mine || !!user?.isAdmin)

  return (
    <article className="space-y-8">
      <div className="flex flex-col gap-6 sm:flex-row">
        <div className="w-40 shrink-0 self-center sm:w-52 sm:self-start">
          <Cover book={book} size="cover" className="shadow-lg" />
        </div>
        <div className="min-w-0 flex-1 space-y-4">
          <div>
            <h1 className="text-3xl leading-tight font-semibold">{book.title}</h1>
            <p className="mt-2 text-lg">
              {book.authors.length === 0 && <span className="muted">{t('book.unknownAuthor')}</span>}
              {book.authors.map((a, i) => (
                <span key={a.id}>
                  {i > 0 && ', '}
                  <Link to={`/authors/${a.id}`} className="link">{displayName(a.name)}</Link>
                </span>
              ))}
            </p>
            {book.series.map((s) => (
              <p key={s.id} className="muted">
                <Link to={`/series/${s.id}`} className="link">{s.name}</Link>
                {s.number > 0 && ` · #${s.number}`}
              </p>
            ))}
          </div>

          <div className="flex flex-wrap gap-2">
            {readable(book.format) && (
              <Link to={`/read/${book.id}`} className="btn-primary">
                <BookOpenText className="h-4 w-4" /> {t('book.read')}
              </Link>
            )}
            <DownloadButton book={book} targets={convertTargets} />
            {sendAs && <SendButton sending={sending} />}
            <StatusControl book={book} look="full" onForget={onShelf ? () => confirm(t('shelf.confirmRemove')) && forget.mutate() : undefined} />
            {canEdit && (
              <Link to={`/book/${book.id}/edit`} className="btn-ghost"><Pencil className="h-4 w-4" /> {t('common.edit')}</Link>
            )}
          </div>

          {/* Without the button only to say why the last book did not go out. */}
          {(sendAs || sending.state.kind === 'failed') && <SendStatus sending={sending} />}

          {upload && (
            <div className="flex flex-wrap items-center gap-3 text-sm">
              <span className="flex items-center gap-1.5">
                {upload.isPrivate ? <Lock className="h-4 w-4 text-accent" /> : <LockOpen className="h-4 w-4 muted" />}
                {upload.isPrivate ? t('upload.privateNote') : t('upload.publicNote')}
              </span>
              {canChangePrivacy && (
                <button
                  className="btn-ghost"
                  onClick={() => privacy.mutate({ upload: upload.id, isPrivate: !upload.isPrivate })}
                  disabled={privacy.isPending}
                >
                  {upload.isPrivate ? t('upload.makePublic') : t('upload.makePrivate')}
                </button>
              )}
            </div>
          )}

          {book.genres.length > 0 && (
            <div className="flex flex-wrap gap-2">
              {book.genres.map((g) => (
                <Link key={g.id} to={`/genres/${g.section}?genre=${g.id}`} className="chip">{g.name}</Link>
              ))}
            </div>
          )}

          <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
            {info.filter(([, v]) => v).map(([k, v]) => (
              <div key={k} className="contents">
                <dt className="muted">{k}</dt>
                <dd className="min-w-0 truncate">{v}</dd>
              </div>
            ))}
          </dl>
        </div>
      </div>

      {book.annotation && (
        <section>
          <h2 className="mb-2 text-lg font-semibold">{t('book.annotation')}</h2>
          <div className="max-w-prose space-y-2 leading-relaxed">
            {book.annotation.split('\n').map((p, i) => <p key={i}>{p}</p>)}
          </div>
        </section>
      )}

      {book.editions > 1 && (
        <section>
          <button className="btn-secondary" onClick={() => setShowEditions((v) => !v)}>
            {t('book.editions', { count: book.editions })}
          </button>
          {showEditions && (
            <div className="mt-4">{editions.isLoading ? <Loading /> : <BookGrid mode="list" books={editions.data?.items.filter((b) => b.id !== book.id) ?? []} />}</div>
          )}
        </section>
      )}
    </article>
  )
}
