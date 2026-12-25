import { useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { ChevronDown, ChevronUp, Search, X } from 'lucide-react'
import clsx from 'clsx'
import type { BookSearch } from '../../hooks/useBookSearch'
import { MAX_HITS } from '../../lib/bookSearch'

/** The search field and what was found, by chapter. */
export function SearchPanel({ search }: { search: BookSearch<unknown> }) {
  const { t } = useTranslation()
  const { state, current } = search
  const [text, setText] = useState(state?.query ?? '')
  const list = useRef<HTMLDivElement>(null)
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined)
  useEffect(() => () => clearTimeout(timer.current), [])
  useEffect(() => {
    // A search can also start from selected text.
    if (state) setText((typed) => (typed.trim() === state.query ? typed : state.query))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [state?.query])
  useEffect(() => {
    list.current?.querySelector('[aria-current="true"]')?.scrollIntoView({ block: 'nearest' })
  }, [current])

  const start = (query: string) => {
    clearTimeout(timer.current)
    if (query) search.search(query)
    else search.clear()
  }
  const type = (value: string) => {
    setText(value)
    clearTimeout(timer.current)
    const query = value.trim()
    if (query === state?.query) return
    if (query.length !== 1) timer.current = setTimeout(() => start(query), 500)
  }

  return (
    <>
      <form
        className="relative border-b border-line p-3" role="search"
        onSubmit={(e) => {
          e.preventDefault()
          if (state?.query === text.trim() && state.hits.length) search.step(1)
          else start(text.trim())
        }}
      >
        <Search className="pointer-events-none absolute top-1/2 left-5.5 h-4 w-4 -translate-y-1/2 muted" aria-hidden />
        <input
          className="input px-9 py-2 [&::-webkit-search-cancel-button]:hidden" type="search" enterKeyHint="search" maxLength={200} autoComplete="off" data-search-field data-autofocus
          value={text} onChange={(e) => type(e.target.value)} placeholder={t('reader.searchHint')} aria-label={t('reader.searchHint')}
        />
        {text && (
          <button type="button" className="absolute top-1/2 right-4 -translate-y-1/2 p-2 muted hover:text-fg" onClick={() => { setText(''); start('') }} aria-label={t('reader.searchClear')}>
            <X className="h-4 w-4" />
          </button>
        )}
      </form>
      {state && (
        <div className="flex min-h-9 items-center border-b border-line px-3 text-xs muted" role="status">
          <span className="flex-1">
            {state.running
              ? t('reader.searching', { count: state.hits.length, percent: Math.round(state.progress * 100) })
              : state.limited ? t('reader.foundLimited', { count: MAX_HITS }) : state.hits.length ? t('reader.found', { count: state.hits.length }) : t('common.nothing')}
            {state.failed && <> {t('reader.searchGaps')}</>}
          </span>
          {state.running && <button className="btn-ghost px-2 py-1 text-xs" onClick={search.stop}>{t('reader.stop')}</button>}
        </div>
      )}
      <div ref={list} className="min-h-0 flex-1 overflow-y-auto pb-3">
        {state?.hits.map((hit, i) => (
          <div key={i}>
            {hit.chapter && hit.chapter !== state.hits[i - 1]?.chapter && <div className="px-3 pt-2.5 pb-1 text-xs font-semibold muted">{hit.chapter}</div>}
            <button
              className={clsx('block w-full px-3 py-1.5 text-left font-serif text-sm -outline-offset-2 hover:bg-accent-faint', i === current && 'bg-accent-faint')}
              aria-current={i === current} onClick={() => search.pick(i)}
            >
              {hit.before}<b className="text-accent">{hit.text}</b>{hit.after}
            </button>
          </div>
        ))}
      </div>
    </>
  )
}

/** Next and previous match over the book, while the list is closed. */
export function SearchSteps({ search, onList }: { search: BookSearch<unknown>; onList: () => void }) {
  const { t } = useTranslation()
  const { state, current } = search
  if (!state) return null
  return (
    <div className="absolute bottom-2.5 left-1/2 z-10 flex max-w-[calc(100%-1rem)] -translate-x-1/2 items-center rounded-full border border-line bg-surface px-1.5 py-0.5 shadow-lg" role="group" aria-label={t('reader.search')}>
      <button className="btn-ghost px-2" onClick={() => search.step(-1)} aria-label={t('reader.previousMatch')} title={`${t('reader.previousMatch')} (Shift+N)`}><ChevronUp className="h-5 w-5" /></button>
      <button className="min-w-0 truncate px-1 text-xs tabular-nums hover:text-accent" onClick={onList}>
        {t('reader.matchOf', { at: current + 1, count: state.hits.length })} · {state.query}
      </button>
      <button className="btn-ghost px-2" onClick={() => search.step(1)} aria-label={t('reader.nextMatch')} title={`${t('reader.nextMatch')} (N)`}><ChevronDown className="h-5 w-5" /></button>
      <button className="btn-ghost px-2" onClick={search.clear} aria-label={t('reader.searchClear')}><X className="h-5 w-5" /></button>
    </div>
  )
}
