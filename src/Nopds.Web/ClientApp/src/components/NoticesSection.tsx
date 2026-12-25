import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useLocation } from 'react-router'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from '../api/client'
import type { Notices } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { mailCode } from '../lib/follows'
import { errorCode } from '../lib/mail'
import { Section } from './ui'

const CODES = ['address', 'eReader', 'tooManyCodes', 'notSent', 'wrongCode', 'codeExpired', 'off'] as const

/** How the user is told about new books of followed authors and series. Not shown when the server offers no way. */
export function NoticesSection() {
  const { t } = useTranslation()
  const { user } = useAuth()
  const { hash } = useLocation()
  const qc = useQueryClient()
  // The Telegram account can be linked and unlinked on the same page.
  const key = ['notices', user?.id, user?.telegramLinked]
  const { data } = useQuery({ queryKey: key, queryFn: () => api<Notices>('/me/notices'), staleTime: 0 })
  const [changing, setChanging] = useState(false)
  const [error, setError] = useState<string>()
  const ref = useRef<HTMLDivElement>(null)
  const shown = !!(data?.telegram || data?.mail)

  useEffect(() => {
    if (shown && hash === '#notices') ref.current?.scrollIntoView({ block: 'start' })
  }, [shown, hash])

  if (!data || !shown) return null
  const { telegram, mail } = data

  const set = async (patch: { telegram?: boolean; mail?: boolean }) => {
    setError(undefined)
    try {
      qc.setQueryData(key, await api<Notices>('/me/notices', { method: 'PUT', json: patch }))
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
      void qc.invalidateQueries({ queryKey: key })
    }
  }

  const asking = !!mail && (changing || (!mail.address && !!mail.newAddress))
  return (
    <div ref={ref} className="scroll-mt-20">
      <Section id="notices" title={t('notices.title')} description={<>{t('notices.hint')} <Link to="/following" className="link">{t('nav.following')}</Link></>}>
        {telegram && (
          <Way
            label={t('notices.telegram')}
            checked={telegram.on}
            disabled={!telegram.linked}
            onChange={(on) => set({ telegram: on })}
            hint={telegram.blocked ? <span className="text-danger">{t('notices.blocked')}</span>
              : !telegram.linked ? t('notices.notLinked')
                : telegram.name ? t('notices.telegramTo', { name: `@${telegram.name}` }) : t('notices.telegramHint')}
          />
        )}
        {mail && (
          <>
            <Way
              label={t('notices.mail')}
              checked={mail.on}
              onChange={(on) => (on && !mail.address ? setChanging(true) : set({ mail: on }))}
              hint={mail.address ? t('notices.mailTo', { address: mail.address }) : t('notices.noAddress')}
            >
              {mail.address && !asking && <button type="button" className="link" onClick={() => setChanging(true)}>{t('notices.change')}</button>}
            </Way>
            {asking && (
              <AddressForm
                mail={mail}
                onClose={() => setChanging(false)}
                onDone={() => {
                  setChanging(false)
                  return qc.invalidateQueries({ queryKey: key })
                }}
              />
            )}
          </>
        )}
        {error && <p role="alert" className="mt-2 text-sm text-danger">{error}</p>}
      </Section>
    </div>
  )
}

/** Like Toggle, but it can be disabled and has room for a button that isn't part of the label. */
function Way({ label, hint, checked, disabled, onChange, children }: {
  label: string
  hint: ReactNode
  checked: boolean
  disabled?: boolean
  onChange: (on: boolean) => void
  children?: ReactNode
}) {
  return (
    <div className="py-1.5">
      <label className={disabled ? 'flex items-start gap-3' : 'flex cursor-pointer items-start gap-3'}>
        <input type="checkbox" className="mt-0.5 h-4 w-4 accent-accent" checked={checked} disabled={disabled} onChange={(e) => onChange(e.target.checked)} />
        <span className="min-w-0">
          <span className={disabled ? 'text-sm font-medium muted' : 'text-sm font-medium'}>{label}</span>
          <span className="block text-xs break-words muted">{hint}</span>
        </span>
      </label>
      {children && <div className="ml-7 text-xs">{children}</div>}
    </div>
  )
}

/** Asks for an address, sends a code there, and takes the code back. */
function AddressForm({ mail, onClose, onDone }: { mail: NonNullable<Notices['mail']>; onClose: () => void; onDone: () => void }) {
  const { t } = useTranslation()
  const [address, setAddress] = useState(mail.newAddress ?? mail.address ?? mail.suggested ?? '')
  const [sentTo, setSentTo] = useState(mail.newAddress)
  const [code, setCode] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()

  const run = async (action: () => Promise<unknown>) => {
    setBusy(true)
    setError(undefined)
    try {
      await action()
    } catch (e) {
      const known = CODES.find((c) => c === errorCode(e))
      setError(known ? t(`notices.errors.${known}`) : e instanceof Error ? e.message : String(e))
      if (known === 'codeExpired') setSentTo(undefined)
    } finally {
      setBusy(false)
    }
  }

  const send = (e: FormEvent) => {
    e.preventDefault()
    const to = address.trim()
    void run(async () => {
      await api('/me/notices/address', { method: 'POST', json: { address: to } })
      setSentTo(to)
      setCode('')
    })
  }

  const confirm = (e: FormEvent) => {
    e.preventDefault()
    void run(async () => {
      await api('/me/notices/address/confirm', { method: 'POST', json: { code: mailCode(code) } })
      onDone()
    })
  }

  return (
    <div className="mt-2 rounded-lg border border-line p-4 sm:ml-7">
      <form onSubmit={send} noValidate className="flex flex-wrap items-end gap-2">
        <label className="block min-w-0 flex-1 basis-56">
          <span className="label">{t('notices.address')}</span>
          <input className="input" type="email" inputMode="email" autoComplete="email" maxLength={254} value={address} onChange={(e) => setAddress(e.target.value)} />
        </label>
        <button className={sentTo ? 'btn-secondary' : 'btn-primary'} disabled={busy || !address.trim()}>{t('notices.send')}</button>
        <button type="button" className="btn-ghost" onClick={onClose}>{t('common.cancel')}</button>
      </form>
      <p className="mt-1 text-xs muted">{t('notices.addressHint')}</p>
      {sentTo && (
        <form onSubmit={confirm} className="mt-3">
          <p role="status" className="mb-2 text-sm break-words text-green-700 dark:text-green-400">{t('notices.sent', { address: sentTo })}</p>
          <label className="label" htmlFor="notice-code">{t('notices.code')}</label>
          <div className="flex flex-wrap gap-2">
            <input
              id="notice-code"
              className="input w-40 tracking-[0.2em]"
              inputMode="numeric"
              autoComplete="one-time-code"
              maxLength={12}
              value={code}
              onChange={(e) => setCode(e.target.value)}
            />
            <button className="btn-primary" disabled={busy || !mailCode(code)}>{t('notices.confirm')}</button>
          </div>
        </form>
      )}
      {error && <p role="alert" className="mt-2 text-sm text-danger">{error}</p>}
    </div>
  )
}
