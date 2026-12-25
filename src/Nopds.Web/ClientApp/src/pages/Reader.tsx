import { lazy, Suspense } from 'react'
import { Link, useParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import { useBook, useConfig } from '../api/hooks'
import type { BookSummary } from '../api/types'
import { BookReader } from '../components/reader/BookReader'
import { ErrorBox, Loading } from '../components/ui'

// Not kept offline with the rest of the app, so it may be missing without a connection or right after an update.
const PdfReader = lazy(() => import('../components/reader/PdfReader').catch(() => ({ default: PdfReaderMissing })))

function PdfReaderMissing({ book }: { book: BookSummary }) {
  const { t } = useTranslation()
  return (
    <div className="mx-auto max-w-lg space-y-4 p-6">
      <ErrorBox error={new Error(t('reader.unavailable'))} />
      <div className="flex gap-2">
        <button className="btn-primary" onClick={() => location.reload()}>{t('reader.tryAgain')}</button>
        <Link className="btn-ghost" to={`/book/${book.id}`}>{t('common.back')}</Link>
      </div>
    </div>
  )
}

/** In-browser reader. Position is saved per user and shared with KOReader (EPUB, PDF). */
export default function Reader() {
  const { id } = useParams()
  const book = useBook(Number(id))
  const config = useConfig()
  if (book.error || config.error) return <ErrorBox error={book.error ?? config.error} />
  if (!book.data || !config.data) return <Loading />
  const summary = book.data.book
  return summary.format.toLowerCase() === 'pdf'
    ? <Suspense fallback={<Loading />}><PdfReader key={summary.id} book={summary} /></Suspense>
    : <BookReader key={summary.id} book={summary} conversions={config.data.readerConversions} />
}
