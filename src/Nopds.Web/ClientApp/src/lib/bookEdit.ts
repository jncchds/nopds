import type { EditField, EditForm, EditValues } from '../api/types'

export const EDIT_FIELDS: EditField[] = ['title', 'authors', 'series', 'genres', 'lang', 'docDate', 'annotation']

/** What the user did to a field since the form was loaded: typed something, or went back to the file's value. */
export type Changes = { [F in EditField]?: { value: EditValues[F] } | 'file' }

/** The value shown in the form. */
export function valueOf<F extends EditField>(form: EditForm, changes: Changes, field: F): EditValues[F] {
  const change = changes[field]
  return change === undefined ? form.values[field] : change === 'file' ? form.original[field] : (change as { value: EditValues[F] }).value
}

/** Whether the field will differ from the file once saved. */
export function isEdited(form: EditForm, changes: Changes, field: EditField): boolean {
  const change = changes[field]
  return change === undefined ? form.edited.includes(field) : change !== 'file' && comparable(field, change.value) !== comparable(field, form.original[field])
}

/** Whether saving would change anything. */
export function hasChanges(form: EditForm, changes: Changes): boolean {
  return EDIT_FIELDS.some(
    (f) => isEdited(form, changes, f) !== form.edited.includes(f) || comparable(f, valueOf(form, changes, f)) !== comparable(f, form.values[f]),
  )
}

/** Body of the save request. Fields that are not listed as edited go back to the file's values. */
export function toInput(form: EditForm, changes: Changes, cover: 'keep' | 'own' | 'none' | 'upload') {
  const v = <F extends EditField>(f: F) => valueOf(form, changes, f)
  return {
    version: form.version,
    edited: EDIT_FIELDS.filter((f) => isEdited(form, changes, f)),
    values: {
      title: v('title'), authors: v('authors'), series: v('series'), genres: v('genres').map((g) => g.code),
      lang: v('lang'), docDate: v('docDate'), annotation: v('annotation'),
    },
    cover,
  }
}

/** Same text for values the server treats as equal: spaces at the ends and empty rows don't count. */
function comparable(field: EditField, value: EditValues[EditField]): string {
  switch (field) {
    case 'authors':
      return JSON.stringify((value as EditValues['authors']).map((a) => a.trim()).filter(Boolean))
    case 'series':
      return JSON.stringify((value as EditValues['series']).filter((s) => s.name.trim()).map((s) => [s.name.trim(), s.number]).sort())
    case 'genres':
      return JSON.stringify((value as EditValues['genres']).map((g) => g.code).sort())
    default:
      return ((value as string | undefined) ?? '').trim()
  }
}
