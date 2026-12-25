import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { useBlocker, useNavigate, useParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { ArrowUp, ImagePlus, ImageOff, Plus, Undo2, X } from 'lucide-react'
import { api, ApiError } from '../api/client'
import { useBook, useEditForm, useGenreList } from '../api/hooks'
import type { BookSummary, EditField, EditForm, EditValues } from '../api/types'
import { useMediaBase } from '../auth/AuthContext'
import { Cover } from '../components/Cover'
import { NameSuggest, Suggest } from '../components/Suggest'
import { ErrorBox, Loading, Modal, PageTitle } from '../components/ui'
import { hasChanges, isEdited, toInput, valueOf, type Changes } from '../lib/bookEdit'
import { languageName } from '../lib/format'

const IMAGE_TYPES = ['image/jpeg', 'image/png', 'image/webp']
const MAX_IMAGE_MB = 10

type CoverDraft = { kind: 'own' | 'none' } | { kind: 'upload'; file: File; url: string }

/** Corrects a book's metadata and cover in the catalog. */
export default function EditBook() {
  const bookId = Number(useParams().id)
  const book = useBook(bookId)
  const form = useEditForm(bookId)
  if (book.isLoading || form.isLoading) return <Loading />
  if (!book.data || !form.data) return <ErrorBox error={book.error ?? form.error} />
  // Another id is another form.
  return <Editor key={bookId} book={book.data.book} form={form.data} reload={form.refetch} />
}

function Editor({ book, form, reload }: { book: BookSummary; form: EditForm; reload: () => Promise<unknown> }) {
  const { t, i18n } = useTranslation()
  const navigate = useNavigate()
  const qc = useQueryClient()
  const base = useMediaBase()
  const genreList = useGenreList()
  const [changes, setChanges] = useState<Changes>({})
  const [cover, setCover] = useState<CoverDraft>()
  const [problem, setProblem] = useState<string>()
  const [conflict, setConflict] = useState(false)
  const [genreText, setGenreText] = useState('')
  const fileInput = useRef<HTMLInputElement>(null)
  const saved = useRef(false)

  const value = <F extends EditField>(f: F) => valueOf(form, changes, f)
  const set = <F extends EditField>(f: F, v: EditValues[F]) => setChanges((c) => ({ ...c, [f]: { value: v } }))
  const dirty = hasChanges(form, changes) || (cover !== undefined && (cover.kind === 'upload' || cover.kind !== form.cover))
  const coverKind = cover?.kind ?? form.cover
  const coverUrl = cover?.kind === 'upload' ? cover.url : undefined
  useEffect(() => () => { if (coverUrl) URL.revokeObjectURL(coverUrl) }, [coverUrl])

  const save = useMutation({
    mutationFn: () => {
      const body = new FormData()
      body.append('edit', JSON.stringify(toInput(form, changes, cover?.kind ?? 'keep')))
      if (cover?.kind === 'upload') body.append('cover', cover.file)
      return api<EditForm>(`/books/${book.id}/edit`, { method: 'PUT', body })
    },
    onSuccess: () => {
      saved.current = true
      // Titles, authors and covers show up all over the app.
      qc.invalidateQueries()
      navigate(`/book/${book.id}`, { replace: true })
    },
    onError: async (e) => {
      if (e instanceof ApiError && e.status === 409) {
        await reload()
        setConflict(true)
        document.getElementById('main')?.scrollTo({ top: 0 })
      }
    },
  })

  const blocker = useBlocker(({ currentLocation, nextLocation }) => dirty && !saved.current && currentLocation.pathname !== nextLocation.pathname)
  useEffect(() => {
    if (!dirty) return
    const warn = (e: BeforeUnloadEvent) => e.preventDefault()
    window.addEventListener('beforeunload', warn)
    return () => window.removeEventListener('beforeunload', warn)
  }, [dirty])

  const submit = (e: FormEvent) => {
    e.preventDefault()
    if (!dirty || save.isPending) return
    setConflict(false)
    if (!value('title').trim()) {
      setProblem(t('bookEdit.errors.titleEmpty'))
      return
    }
    setProblem(undefined)
    save.mutate()
  }

  const chooseImage = (file: File | undefined) => {
    if (fileInput.current) fileInput.current.value = ''
    if (!file) return
    const wrong = !IMAGE_TYPES.includes(file.type) ? 'coverType' : file.size > MAX_IMAGE_MB * 1024 * 1024 ? 'coverTooLarge' : undefined
    setProblem(wrong && t(`bookEdit.errors.${wrong}`))
    if (!wrong) setCover({ kind: 'upload', file, url: URL.createObjectURL(file) })
  }

  const resetAll = () => {
    setChanges({ title: 'file', authors: 'file', series: 'file', genres: 'file', lang: 'file', docDate: 'file', annotation: 'file' })
    setCover(form.cover === 'own' ? undefined : { kind: 'own' })
    setProblem(undefined)
  }

  const errorCode = save.error instanceof ApiError ? (save.error.body as { code?: string } | undefined)?.code : undefined
  const error = conflict || errorCode === 'conflict' ? undefined : problem ?? (save.error && (serverProblem(errorCode, t) ?? save.error))
  const authors = value('authors')
  const series = value('series')
  const genres = value('genres')
  const lang = value('lang') ?? ''
  const typedGenre = genreText.trim().toLocaleLowerCase()
  const genreOptions = typedGenre
    ? (genreList.data ?? []).flatMap((s) => s.genres.map((g) => ({ key: g.code, label: g.name, hint: s.name })))
        .filter((g) => (g.label.toLocaleLowerCase().includes(typedGenre) || g.key === typedGenre) && !genres.some((x) => x.code === g.key))
        .slice(0, 30)
    : []

  const field = (f: EditField, children: ReactNode, opts: { file: string; id?: string; hint?: string }) => (
    <Field
      label={t(`bookEdit.${f}`)}
      htmlFor={opts.id}
      edited={isEdited(form, changes, f)}
      file={opts.file}
      hint={opts.hint}
      onReset={() => setChanges((c) => ({ ...c, [f]: 'file' }))}
    >
      {children}
    </Field>
  )
  const original = form.original

  return (
    <form onSubmit={submit}>
      <PageTitle subtitle={<><span className="break-all">{book.fileName}</span> · {t('bookEdit.subtitle')}</>}>{t('bookEdit.heading')}</PageTitle>

      {conflict && (
        <div className="mb-5 rounded-[10px] border border-accent bg-accent-faint px-4 py-3 text-sm" role="alert">
          <strong>{t('bookEdit.conflict')}</strong> {t('bookEdit.conflictHint')}
        </div>
      )}

      <div className="grid items-start gap-6 md:grid-cols-[13rem_1fr]">
        <div className="grid grid-cols-[7rem_1fr] items-start gap-4 md:block">
          <Cover
            book={{ ...book, title: value('title') || book.title }}
            size="cover"
            className="shadow-lg"
            src={
              coverKind === 'none' ? null
              : cover?.kind === 'upload' ? cover.url
              : cover?.kind === 'own' ? `${base}/cover/${book.id}?own=1&v=${form.coverVersion}`
              : undefined
            }
          />
          <div className="space-y-2 md:mt-3" role="group" aria-label={t('bookEdit.cover')}>
            <FieldHead label={t('bookEdit.cover')} edited={coverKind !== 'own'} />
            <button type="button" className="btn-secondary w-full" onClick={() => fileInput.current?.click()}>
              <ImagePlus className="h-4 w-4" /> {t('bookEdit.chooseImage')}
            </button>
            <input ref={fileInput} type="file" accept={IMAGE_TYPES.join(',')} className="hidden" onChange={(e) => chooseImage(e.target.files?.[0])} />
            {coverKind !== 'none' && (
              <button type="button" className="btn-secondary w-full" onClick={() => setCover({ kind: 'none' })}>
                <ImageOff className="h-4 w-4" /> {t('bookEdit.noCover')}
              </button>
            )}
            {coverKind !== 'own' && (
              <button type="button" className="btn-ghost w-full text-accent" onClick={() => setCover({ kind: 'own' })}>
                <Undo2 className="h-4 w-4" /> {t('bookEdit.ownCover')}
              </button>
            )}
            <p className="text-xs muted">{t('bookEdit.imageHint', { size: MAX_IMAGE_MB })}</p>
          </div>
        </div>

        <div className="card min-w-0 space-y-5 p-4 sm:p-5">
          {field('title', <input id="edit-title" className="input" maxLength={512} required value={value('title')} onChange={(e) => set('title', e.target.value)} />,
            { id: 'edit-title', file: original.title })}

          {field('authors', (
            <>
              {authors.map((a, i) => (
                <div key={i} className="relative mb-1.5 flex items-center gap-1.5">
                  <NameSuggest
                    kind="authors"
                    label={t('bookEdit.author', { number: i + 1 })}
                    maxLength={256}
                    autoFocus={a === ''}
                    value={a}
                    onChange={(v) => set('authors', authors.with(i, v))}
                  />
                  <IconButton label={t('bookEdit.moveUp')} disabled={i === 0} onClick={() => set('authors', authors.with(i - 1, a).with(i, authors[i - 1]))}>
                    <ArrowUp className="h-4 w-4" />
                  </IconButton>
                  <IconButton label={t('bookEdit.remove')} onClick={() => set('authors', authors.toSpliced(i, 1))}><X className="h-4 w-4" /></IconButton>
                </div>
              ))}
              <AddButton onClick={() => set('authors', [...authors, ''])}>{t('bookEdit.addAuthor')}</AddButton>
            </>
          ), { file: original.authors.join(', '), hint: t('bookEdit.authorsHint') })}

          {field('series', (
            <>
              {series.map((s, i) => (
                <div key={i} className="relative mb-1.5 flex items-center gap-1.5">
                  <NameSuggest
                    kind="series"
                    label={t('bookEdit.series')}
                    maxLength={256}
                    autoFocus={s.name === ''}
                    value={s.name}
                    onChange={(v) => set('series', series.with(i, { ...s, name: v }))}
                  />
                  <input
                    className="input w-20 shrink-0"
                    type="number"
                    min={0}
                    max={1_000_000}
                    aria-label={t('bookEdit.number')}
                    placeholder="#"
                    value={s.number || ''}
                    onChange={(e) => set('series', series.with(i, { ...s, number: Math.trunc(Number(e.target.value)) || 0 }))}
                  />
                  <IconButton label={t('bookEdit.remove')} onClick={() => set('series', series.toSpliced(i, 1))}><X className="h-4 w-4" /></IconButton>
                </div>
              ))}
              <AddButton onClick={() => set('series', [...series, { name: '', number: 0 }])}>{t('bookEdit.addSeries')}</AddButton>
            </>
          ), { file: original.series.map((s) => (s.number > 0 ? `${s.name} #${s.number}` : s.name)).join(', ') })}

          {field('genres', (
            <>
              {genres.length > 0 && (
                <ul className="mb-1.5 flex flex-wrap gap-1.5">
                  {genres.map((g) => (
                    <li key={g.code}>
                      <button type="button" className="chip gap-1 py-1" aria-label={`${t('bookEdit.remove')}: ${g.name}`} onClick={() => set('genres', genres.filter((x) => x.code !== g.code))}>
                        {g.name} <X className="h-3 w-3" />
                      </button>
                    </li>
                  ))}
                </ul>
              )}
              <div className="relative flex">
                <Suggest
                  label={t('bookEdit.genres')}
                  placeholder={t('bookEdit.addGenre')}
                  options={genreOptions}
                  value={genreText}
                  onChange={setGenreText}
                  onPick={(o) => {
                    set('genres', [...genres, { code: o.key, name: o.label }])
                    setGenreText('')
                  }}
                />
              </div>
            </>
          ), { file: original.genres.map((g) => g.name).join(', ') })}

          <div className="grid gap-5 sm:grid-cols-2">
            {field('lang', <input id="edit-lang" className="input" maxLength={16} value={lang} onChange={(e) => set('lang', e.target.value)} />,
              { id: 'edit-lang', file: original.lang ?? '', hint: lang.trim() ? languageName(lang.trim(), i18n.language) : t('bookEdit.langHint') })}
            {field('docDate', <input id="edit-date" className="input" maxLength={32} value={value('docDate') ?? ''} onChange={(e) => set('docDate', e.target.value)} />,
              { id: 'edit-date', file: original.docDate ?? '' })}
          </div>

          {field('annotation', <textarea id="edit-annotation" className="input" rows={8} maxLength={10000} value={value('annotation') ?? ''} onChange={(e) => set('annotation', e.target.value)} />,
            { id: 'edit-annotation', file: original.annotation ?? '' })}
        </div>
      </div>

      <div className="sticky -bottom-6 z-10 -mx-4 mt-6 -mb-6 border-t border-line bg-surface px-4 py-3 md:-mx-8 md:px-8">
        {error !== undefined && error !== null && <div className="mb-3"><ErrorBox error={error} /></div>}
        <div className="flex flex-wrap items-center gap-2">
          <button type="button" className="btn-ghost order-last w-full sm:order-first sm:mr-auto sm:w-auto" onClick={resetAll}>
            <Undo2 className="h-4 w-4" /> {t('bookEdit.resetAll')}
          </button>
          <button type="button" className="btn-secondary" onClick={() => navigate(`/book/${book.id}`)}>{t('common.cancel')}</button>
          <button className="btn-primary max-sm:flex-1" disabled={!dirty || save.isPending}>{save.isPending ? t('bookEdit.saving') : t('common.save')}</button>
        </div>
      </div>

      <Modal open={blocker.state === 'blocked'} onClose={() => blocker.reset?.()} title={t('bookEdit.leave')}>
        <p className="muted">{t('bookEdit.leaveHint')}</p>
        <div className="mt-4 flex flex-wrap justify-end gap-2">
          <button type="button" className="btn-secondary" onClick={() => blocker.proceed?.()}>{t('bookEdit.leaveNow')}</button>
          <button type="button" className="btn-primary" onClick={() => blocker.reset?.()}>{t('bookEdit.stay')}</button>
        </div>
      </Modal>
    </form>
  )
}

function serverProblem(code: string | undefined, t: (key: string) => string) {
  if (code === 'title.empty') return t('bookEdit.errors.titleEmpty')
  if (code === 'cover.type') return t('bookEdit.errors.coverType')
  if (code === 'cover.tooLarge') return t('bookEdit.errors.coverTooLarge')
  if (code === 'lang.invalid') return t('bookEdit.errors.langInvalid')
  if (code?.endsWith('.tooLong')) return `${t(`bookEdit.${code.split('.')[0]}`)}: ${t('bookEdit.errors.tooLong')}`
  return undefined
}

function FieldHead({ label, htmlFor, edited }: { label: string; htmlFor?: string; edited: boolean }) {
  const { t } = useTranslation()
  return (
    <div className="mb-1 flex min-h-6 items-center gap-2">
      {htmlFor ? <label htmlFor={htmlFor} className="text-sm font-medium text-muted">{label}</label> : <span className="text-sm font-medium text-muted">{label}</span>}
      {edited && <span className="pill-leaf">{t('bookEdit.edited')}</span>}
    </div>
  )
}

/** A labelled field; when it is edited, also the file's value and the way back to it. */
function Field({ label, htmlFor, edited, file, hint, onReset, children }: {
  label: string
  htmlFor?: string
  edited: boolean
  file: string
  hint?: string
  onReset: () => void
  children: ReactNode
}) {
  const { t } = useTranslation()
  return (
    <div role={htmlFor ? undefined : 'group'} aria-label={htmlFor ? undefined : label} className="min-w-0">
      <FieldHead label={label} htmlFor={htmlFor} edited={edited} />
      {children}
      {(hint || edited) && (
        <div className="mt-1 flex flex-wrap items-center gap-x-2 gap-y-0.5 text-xs muted">
          {hint && <span>{hint}</span>}
          {edited && <span className="line-clamp-2 min-w-0 break-words">{t('bookEdit.inFile', { value: file || t('bookEdit.empty') })}</span>}
          {edited && (
            <button type="button" className="link inline-flex items-center gap-1 py-0.5" onClick={onReset}>
              <Undo2 className="h-3 w-3" /> {t('bookEdit.reset')}
            </button>
          )}
        </div>
      )}
    </div>
  )
}

function IconButton({ label, children, ...props }: { label: string; children: ReactNode; disabled?: boolean; onClick: () => void }) {
  return (
    <button
      type="button"
      title={label}
      aria-label={label}
      className="inline-flex h-8 w-8 shrink-0 items-center justify-center rounded-md border border-line text-muted hover:border-accent hover:text-fg disabled:opacity-40"
      {...props}
    >
      {children}
    </button>
  )
}

function AddButton({ children, onClick }: { children: ReactNode; onClick: () => void }) {
  return (
    <button type="button" className="link inline-flex items-center gap-1 py-0.5 text-xs" onClick={onClick}>
      <Plus className="h-3 w-3" /> {children}
    </button>
  )
}
