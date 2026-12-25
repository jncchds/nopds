import { useTranslation } from 'react-i18next'
import type { BookSort, LangCode } from '../api/types'
import { useConfig } from '../api/hooks'
import { AlphabetBar, LangTabs } from '../components/Alphabet'
import { BookFilters, NoFilteredBooks } from '../components/BookFilters'
import { InfiniteBooks } from '../components/InfiniteBooks'
import { PageTitle } from '../components/ui'
import { useBookFilters, useUrlParams } from '../hooks/useUrlParams'

export default function Books() {
  const { t } = useTranslation()
  const [params, update] = useUrlParams()
  const { language, format, active } = useBookFilters()
  const config = useConfig()
  const lang = (params.get('lang') as LangCode) ?? 'all'
  const prefix = params.get('prefix') ?? ''
  const sort = (params.get('sort') as BookSort) ?? 'title'

  return (
    <>
      <PageTitle
        actions={
          <>
            <select className="input w-auto" value={sort} onChange={(e) => update({ sort: e.target.value === 'title' ? undefined : e.target.value })}>
              <option value="title">{t('sort.title')}</option>
              <option value="added">{t('sort.added')}</option>
            </select>
            <BookFilters />
          </>
        }
      >
        {t('nav.books')}
      </PageTitle>
      {sort === 'title' && (
        <>
          <LangTabs value={lang} onChange={(v) => update({ lang: v === 'all' ? undefined : v, prefix: undefined })} />
          {config.data?.alphabetMenu !== false && (
            <AlphabetBar kind="books" lang={lang} prefix={prefix} split={config.data?.splitItems ?? 300} filter={{ language, format }} onPrefix={(p) => update({ prefix: p || undefined })} />
          )}
        </>
      )}
      <InfiniteBooks
        filter={{ lang: lang === 'all' ? undefined : lang, q: prefix || undefined, match: 'begins', sort, language, format }}
        empty={active ? <NoFilteredBooks /> : undefined}
      />
    </>
  )
}
