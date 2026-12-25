import { useTranslation } from 'react-i18next'
import { useFilterValues } from '../api/hooks'
import { useBookFilters } from '../hooks/useUrlParams'
import { languageName } from '../lib/format'
import { Empty } from './ui'

/** Language and format selects for the book list below them. */
export function BookFilters() {
  const { t, i18n } = useTranslation()
  const { language, format, active, update } = useBookFilters()
  const values = useFilterValues()
  // A value from a shared link stays selectable even when this user has no such books.
  const withCurrent = (list: string[] | undefined, current: string | undefined) =>
    current && !list?.includes(current) ? [...(list ?? []), current] : (list ?? [])
  return (
    <>
      <select
        className="input w-auto max-w-44"
        aria-label={t('book.language')}
        value={language ?? ''}
        onChange={(e) => update({ language: e.target.value })}
      >
        <option value="">{t('filter.allLanguages')}</option>
        {withCurrent(values.data?.languages, language).map((l) => <option key={l} value={l}>{languageName(l, i18n.language)}</option>)}
      </select>
      <select
        className="input w-auto max-w-44"
        aria-label={t('book.format')}
        value={format ?? ''}
        onChange={(e) => update({ format: e.target.value })}
      >
        <option value="">{t('filter.allFormats')}</option>
        {withCurrent(values.data?.formats, format).map((f) => <option key={f} value={f}>{f.toUpperCase()}</option>)}
      </select>
      {active && (
        <button className="btn-ghost" onClick={() => update({ language: undefined, format: undefined })}>{t('filter.clear')}</button>
      )}
    </>
  )
}

/** Shown when the filters, not the search or the list itself, leave nothing. */
export function NoFilteredBooks() {
  const { t } = useTranslation()
  return <Empty>{t('filter.none')}</Empty>
}
