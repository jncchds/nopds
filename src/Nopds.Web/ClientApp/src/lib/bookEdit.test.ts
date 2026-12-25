import { expect, it } from 'vitest'
import type { EditForm } from '../api/types'
import { hasChanges, isEdited, toInput, valueOf, type Changes } from './bookEdit'

const form: EditForm = {
  version: 'v1',
  values: { title: 'Right', authors: ['Cook Robin'], series: [], genres: [{ code: 'sf', name: 'SF' }], lang: 'en' },
  original: { title: 'Wrong', authors: ['Cook Robin'], series: [], genres: [{ code: 'sf', name: 'SF' }], lang: 'en', annotation: 'Text' },
  edited: ['title', 'annotation'],
  cover: 'own',
  coverVersion: 0,
}

it('keeps earlier edits when nothing is touched', () => {
  expect(hasChanges(form, {})).toBe(false)
  expect(toInput(form, {}, 'keep')).toMatchObject({ version: 'v1', edited: ['title', 'annotation'], values: { title: 'Right', genres: ['sf'] }, cover: 'keep' })
})

it('goes back to the value of the file', () => {
  const changes: Changes = { title: 'file' }
  expect(valueOf(form, changes, 'title')).toBe('Wrong')
  expect(isEdited(form, changes, 'title')).toBe(false)
  expect(hasChanges(form, changes)).toBe(true)
  expect(toInput(form, changes, 'keep').edited).toEqual(['annotation'])
})

it('does not count what makes no difference', () => {
  expect(hasChanges(form, { authors: { value: ['Cook Robin ', ''] }, title: { value: 'Right' }, lang: 'file' })).toBe(false)
  // The file's own value typed in again is no edit.
  expect(isEdited(form, { title: { value: ' Wrong ' } }, 'title')).toBe(false)
})

it('counts an emptied field and the order of authors as edits', () => {
  expect(isEdited(form, { lang: { value: '' } }, 'lang')).toBe(true)
  const two = { ...form, original: { ...form.original, authors: ['A', 'B'] } }
  expect(isEdited(two, { authors: { value: ['B', 'A'] } }, 'authors')).toBe(true)
})

it("keeps the user's changes on top of somebody else's", () => {
  const theirs: EditForm = { ...form, version: 'v2', values: { ...form.values, title: 'Theirs', lang: 'uk' }, edited: ['title', 'lang'] }
  expect(toInput(theirs, { title: { value: 'Mine' } }, 'keep')).toMatchObject({ version: 'v2', edited: ['title', 'lang'], values: { title: 'Mine', lang: 'uk' } })
})
