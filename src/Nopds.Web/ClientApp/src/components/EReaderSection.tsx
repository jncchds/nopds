import { useEffect, useRef, useState, type FormEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useLocation } from 'react-router'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../api/client'
import type { EReader } from '../api/types'
import { errorCode } from '../lib/mail'
import { CopyField, ErrorBox, Section } from './ui'

/** Where the user's books are sent, and which sender Amazon has to be told about. Only shown while the library can send mail. */
export function EReaderSection() {
  const { t } = useTranslation()
  const { hash } = useLocation()
  const q = useQuery({ queryKey: ['ereader'], queryFn: () => api<EReader>('/me/ereader'), staleTime: 0 })
  const ref = useRef<HTMLDivElement>(null)
  const loaded = !!q.data

  useEffect(() => {
    if (loaded && hash === '#ereader') {
      ref.current?.scrollIntoView({ block: 'start' })
      ref.current?.querySelector('input')?.focus({ preventScroll: true })
    }
  }, [loaded, hash])

  return (
    <div ref={ref} className="scroll-mt-20">
      <Section id="ereader" title={t('ereader.title')} description={t('ereader.hint')}>
        {q.error && <ErrorBox error={q.error} />}
        {q.data && <EReaderForm data={q.data} />}
      </Section>
    </div>
  )
}

function EReaderForm({ data }: { data: EReader }) {
  const { t } = useTranslation()
  const qc = useQueryClient()
  const [address, setAddress] = useState(data.address ?? '')
  const [message, setMessage] = useState<{ ok: boolean; text: string }>()

  const save = async (e: FormEvent) => {
    e.preventDefault()
    try {
      const saved = await api<EReader>('/me/ereader', { method: 'PUT', json: { address: address.trim() } })
      qc.setQueryData(['ereader'], saved)
      void qc.invalidateQueries({ queryKey: ['send'] })
      setAddress(saved.address ?? '')
      setMessage({ ok: true, text: saved.address ? t('settings.saved') : t('ereader.removed') })
    } catch (error) {
      setMessage({ ok: false, text: errorCode(error) === 'address' ? t('ereader.invalid') : error instanceof Error ? error.message : String(error) })
    }
  }

  return (
    <>
      <form onSubmit={save} noValidate className="flex flex-wrap items-end gap-2">
        <label className="block min-w-0 flex-1 basis-56">
          <span className="label">{t('ereader.address')}</span>
          <input
            className="input"
            type="email"
            inputMode="email"
            autoComplete="off"
            maxLength={254}
            placeholder="name@kindle.com"
            value={address}
            aria-invalid={message?.ok === false}
            onChange={(e) => { setAddress(e.target.value); setMessage(undefined) }}
          />
        </label>
        <button className="btn-primary">{t('common.save')}</button>
      </form>
      <p role="status" className={message?.ok === false ? 'mt-2 text-sm text-red-700 dark:text-red-400' : 'mt-2 text-sm muted empty:mt-0'}>{message?.text}</p>
      <div className="mt-4 space-y-3 rounded-lg border border-line p-4 text-sm">
        <h3 className="font-semibold">{t('ereader.kindle')}</h3>
        <p>{t('ereader.kindleHint')}</p>
        <CopyField label={t('ereader.sender')} value={data.sender} />
        <p className="muted">
          {t('ereader.kindlePath')}{' '}
          <a className="link" href="https://www.amazon.com/mycd" target="_blank" rel="noreferrer">Manage Your Content and Devices</a>
          {' → Preferences → Personal Document Settings → Approved Personal Document Email List. '}
          {t('ereader.kindleOwn')}
        </p>
      </div>
    </>
  )
}
