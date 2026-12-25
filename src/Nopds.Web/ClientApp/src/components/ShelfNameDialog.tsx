import { useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { api } from '../api/client'
import { useShelfChange, useShelfError } from '../hooks/useShelves'
import { Modal } from './ui'

/** Asks for a shelf's name: of a new shelf, or a new name for `shelf`. Mount it only while it is open. */
export function ShelfNameDialog({ shelf, onClose }: { shelf?: { id: number; name: string }; onClose: () => void }) {
  const { t } = useTranslation()
  const message = useShelfError()
  const [name, setName] = useState(shelf?.name ?? '')
  const save = useShelfChange(() => api(shelf ? `/shelves/${shelf.id}` : '/shelves', { method: shelf ? 'PUT' : 'POST', json: { name } }))
  const submit = (e: FormEvent) => {
    e.preventDefault()
    if (name.trim() && !save.isPending) save.mutate(undefined, { onSuccess: onClose })
  }
  return (
    <Modal open onClose={onClose} title={t(shelf ? 'shelves.rename' : 'shelves.create')}>
      <form onSubmit={submit} className="space-y-4">
        <label className="block">
          <span className="label">{t('shelves.name')}</span>
          <input className="input" value={name} maxLength={100} autoFocus onChange={(e) => setName(e.target.value)} />
        </label>
        {save.error && <p role="alert" className="text-sm text-danger">{message(save.error)}</p>}
        <div className="flex justify-end gap-2">
          <button type="button" className="btn-ghost" onClick={onClose}>{t('common.cancel')}</button>
          <button className="btn-primary" disabled={!name.trim() || save.isPending}>{t('common.save')}</button>
        </div>
      </form>
    </Modal>
  )
}
