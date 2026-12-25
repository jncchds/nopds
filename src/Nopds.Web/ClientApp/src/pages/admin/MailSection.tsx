import { useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { useSearchParams } from 'react-router'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import clsx from 'clsx'
import { Check, CircleAlert, Send } from 'lucide-react'
import { api } from '../../api/client'
import type { MailFailure, MailProvider, MailSecurity, MailSettings } from '../../api/types'
import { CopyField, ErrorBox, Loading, Spinner, Toggle } from '../../components/ui'
import { errorCode, mailForm, mailInput, needsPasswordAgain, redirectAddress, withSecurity, type MailForm } from '../../lib/mail'

/** What the page is told in its address when the browser comes back from Google. */
const RESULTS = ['connected', 'denied', 'noPermission', 'expired', 'failed']
const GMAIL_API = 'https://console.cloud.google.com/apis/library/gmail.googleapis.com'

export function MailSection() {
  const q = useQuery({ queryKey: ['admin', 'mail'], queryFn: () => api<MailSettings>('/admin/mail'), staleTime: 0, refetchOnWindowFocus: false })
  if (q.isLoading) return <Loading />
  if (q.error) return <ErrorBox error={q.error} />
  return <MailCard saved={q.data!} />
}

type Outcome = { ok: boolean; text: string; detail?: string }
type Busy = 'save' | 'connect' | 'disconnect' | 'test'

function MailCard({ saved }: { saved: MailSettings }) {
  const { t } = useTranslation()
  const qc = useQueryClient()
  const [params, setParams] = useSearchParams()
  const [form, setForm] = useState(() => mailForm(saved, window.location.origin))
  const [busy, setBusy] = useState<Busy>()
  const [outcome, setOutcome] = useState<Outcome>()
  const [test, setTest] = useState<Outcome>()
  const [to, setTo] = useState('')
  const ref = useRef<HTMLElement>(null)

  const returned = params.get('google')
  const [connection, setConnection] = useState<Outcome | undefined>(() =>
    returned && RESULTS.includes(returned) ? { ok: returned === 'connected', text: t(`mail.result.${returned}`) } : undefined)
  useEffect(() => {
    if (!returned) return
    ref.current?.scrollIntoView({ block: 'start' })
    setParams((p) => { p.delete('google'); return p }, { replace: true })
  }, [returned, setParams])

  const set = (patch: Partial<MailForm>) => {
    setForm((f) => ({ ...f, ...patch }))
    setOutcome(undefined)
    setTest(undefined)
  }

  const store = (next: MailSettings) => {
    qc.setQueryData(['admin', 'mail'], next)
    // The send button and the e-reader address come and go with these settings.
    for (const key of ['config', 'book', 'send', 'ereader']) void qc.invalidateQueries({ queryKey: [key] })
  }

  const explain = (error: unknown): Outcome => {
    const code = errorCode(error)
    return { ok: false, text: code === 'publicUrl' && form.provider === 'smtp' ? t('mail.invalid.publicUrlSmtp') : code ? t(`mail.invalid.${code}`) : error instanceof Error ? error.message : String(error) }
  }

  const run = async (what: Busy, show: (o?: Outcome) => void, action: () => Promise<Outcome | undefined>) => {
    if (busy) return
    setBusy(what)
    show(undefined)
    try {
      show(await action())
    } catch (error) {
      show(explain(error))
    } finally {
      setBusy(undefined)
    }
  }

  const put = async () => {
    const next = await api<MailSettings>('/admin/mail', { method: 'PUT', json: mailInput(form, saved) })
    store(next)
    // The other way's unsaved fields are not sent, so they are not lost either.
    setForm((f) => ({ ...mailForm(next, window.location.origin), ...(form.provider === 'google' ? smtpPart(f) : googlePart(f)) }))
  }

  const save = (e: FormEvent) => {
    e.preventDefault()
    void run('save', setOutcome, async () => {
      await put()
      return { ok: true, text: t('settings.saved') }
    })
  }

  const connect = () =>
    run('connect', setConnection, async () => {
      await put()
      const { url } = await api<{ url: string }>('/admin/mail/google', { method: 'POST' })
      window.location.assign(url)
      return undefined
    })

  const disconnect = () => {
    if (!confirm(t('mail.disconnectConfirm'))) return
    void run('disconnect', setConnection, async () => {
      const r = await api<{ revoked: boolean; mail: MailSettings }>('/admin/mail/google', { method: 'DELETE' })
      store(r.mail)
      return r.revoked ? { ok: true, text: t('mail.disconnected') } : { ok: false, text: t('mail.notRevoked') }
    })
  }

  const sendTest = (e: FormEvent) => {
    e.preventDefault()
    void run('test', setTest, async () => {
      const r = await api<{ sent: boolean; failure?: MailFailure; detail?: string }>('/admin/mail/test', { method: 'POST', json: { to, mail: mailInput(form, saved) } })
      return r.sent ? { ok: true, text: t('mail.testOk') } : { ok: false, text: t('send.failed', { reason: t(`mailFailure.${r.failure ?? 'error'}`) }), detail: r.detail }
    })
  }

  return (
    <section ref={ref} id="mail" className="card max-w-3xl scroll-mt-20 space-y-4 p-5">
      <form onSubmit={save} noValidate className="space-y-4">
        <div>
          <div className="flex flex-wrap items-center gap-3">
            <h2 className="font-semibold">{t('mail.title')}</h2>
            <span className={clsx('chip', saved.configured && 'text-green-700 dark:text-green-400')}>
              {saved.configured ? t('mail.ready') : saved.enabled ? t('mail.incomplete') : t('mail.off')}
            </span>
          </div>
          <p className="mt-1 text-sm muted">{t('mail.hint')}</p>
        </div>

        <Toggle checked={form.enabled} onChange={(enabled) => set({ enabled })} label={t('mail.enabled')} />
        <Provider value={form.provider} onChange={(provider) => set({ provider })} />

        {form.provider === 'smtp' ? <SmtpFields form={form} saved={saved} set={set} /> : <GoogleFields form={form} saved={saved} set={set} />}

        {form.provider === 'google' && (
          <div className="space-y-3 rounded-lg border border-line p-4 text-sm">
            <Connection saved={saved} />
            <div className="flex flex-wrap items-center gap-2">
              <button type="button" className={saved.googleState === 'connected' ? 'btn-secondary' : 'btn-primary'} onClick={connect} aria-disabled={!!busy}>
                {busy === 'connect' && <Spinner className="h-4 w-4 text-current" />}
                {saved.googleState === 'connected' ? t('mail.connectOther') : saved.googleState === 'notConnected' ? t('mail.connect') : t('mail.connectAgain')}
              </button>
              {saved.googleState !== 'notConnected' && (
                <button type="button" className="btn-ghost" onClick={disconnect} aria-disabled={!!busy}>{t('mail.disconnect')}</button>
              )}
            </div>
            <p className="text-xs muted">{t('mail.connectHint')}</p>
            <Result value={connection} />
          </div>
        )}

        <div className="flex flex-wrap items-center gap-3">
          <button className="btn-primary" aria-disabled={!!busy}>{t('mail.save')}</button>
          <Result value={outcome} />
        </div>
      </form>

      <form onSubmit={sendTest} noValidate className="space-y-2 border-t border-line pt-4">
        <div className="flex flex-wrap items-end gap-2">
          <label className="block min-w-0 flex-1 basis-56">
            <span className="label">{t('mail.testTo')}</span>
            <input className="input" type="email" autoComplete="email" value={to} onChange={(e) => setTo(e.target.value)} />
          </label>
          <button className="btn-secondary" aria-disabled={!!busy}>
            {busy === 'test' ? <Spinner className="h-4 w-4" /> : <Send className="h-4 w-4" />} {t('mail.testSend')}
          </button>
        </div>
        <p className="text-xs muted">{t('mail.testHint')}</p>
        <Result value={test} />
      </form>
    </section>
  )
}

const smtpPart = ({ host, port, security, userName, password, removePassword, senderAddress }: MailForm) => ({ host, port, security, userName, password, removePassword, senderAddress })
const googlePart = ({ googleClientId, googleClientSecret }: MailForm) => ({ googleClientId, googleClientSecret })

function Provider({ value, onChange }: { value: MailProvider; onChange: (v: MailProvider) => void }) {
  const { t } = useTranslation()
  return (
    <fieldset>
      <legend className="sr-only">{t('mail.provider')}</legend>
      <div className="flex flex-wrap gap-2">
        {(['smtp', 'google'] as const).map((p) => (
          <label key={p} className={clsx('btn-secondary cursor-pointer has-focus-visible:ring-2 has-focus-visible:ring-accent', value === p && 'border-accent bg-accent-faint text-accent')}>
            <input type="radio" name="mail-provider" className="sr-only" checked={value === p} onChange={() => onChange(p)} />
            {p === 'smtp' ? t('mail.smtp') : t('mail.google')}
          </label>
        ))}
      </div>
    </fieldset>
  )
}

interface FieldsProps {
  form: MailForm
  saved: MailSettings
  set: (patch: Partial<MailForm>) => void
}

function SmtpFields({ form, saved, set }: FieldsProps) {
  const { t } = useTranslation()
  const again = needsPasswordAgain(form, saved)
  const stored = saved.passwordState === 'stored' && !form.removePassword
  return (
    <div className="grid gap-4 sm:grid-cols-2">
      <Field label={t('mail.host')}>
        <input className="input" autoComplete="off" autoCapitalize="none" spellCheck={false} placeholder="smtp.example.org" value={form.host} onChange={(e) => set({ host: e.target.value })} />
      </Field>
      <div className="grid grid-cols-2 gap-4">
        <Field label={t('mail.security')} hint={form.security === 'none' && <span className="text-red-700 dark:text-red-400">{t('mail.notEncrypted')}</span>}>
          <select className="input" value={form.security} onChange={(e) => set(withSecurity(form, e.target.value as MailSecurity))}>
            <option value="startTls">STARTTLS</option>
            <option value="tls">TLS</option>
            <option value="none">{t('mail.securityNone')}</option>
          </select>
        </Field>
        <Field label={t('mail.port')}>
          <input className="input" type="number" min={1} max={65535} value={form.port} onChange={(e) => set({ port: e.target.value })} />
        </Field>
      </div>
      <Field label={t('mail.userName')} hint={t('mail.userNameHint')}>
        <input className="input" autoComplete="off" autoCapitalize="none" spellCheck={false} value={form.userName} onChange={(e) => set({ userName: e.target.value })} />
      </Field>
      <div>
        <Field label={t('mail.password')}>
          <input
            className="input"
            type="password"
            autoComplete="new-password"
            placeholder={stored && !again ? t('mail.passwordStored') : ''}
            value={form.password}
            onChange={(e) => set({ password: e.target.value, removePassword: false })}
          />
        </Field>
        <p className="mt-1 text-xs muted">
          {form.removePassword ? (
            <>{t('mail.passwordRemoved')} <button type="button" className="link" onClick={() => set({ removePassword: false })}>{t('mail.undo')}</button></>
          ) : saved.passwordState === 'unreadable' && !form.password ? (
            <span className="text-red-700 dark:text-red-400">{t('mail.unreadable')}</span>
          ) : again ? (
            <span className="text-red-700 dark:text-red-400">{t('mail.passwordAgain')}</span>
          ) : stored ? (
            <>{t('mail.keep')} <button type="button" className="link" onClick={() => set({ password: '', removePassword: true })}>{t('mail.passwordRemove')}</button></>
          ) : null}
        </p>
      </div>
      <Field label={t('mail.sender')} hint={t('mail.senderHint')}>
        <input className="input" type="email" autoComplete="off" value={form.senderAddress} onChange={(e) => set({ senderAddress: e.target.value })} />
      </Field>
      <SenderName form={form} set={set} />
      <MaxSize form={form} set={set} hint={t('mail.maxSizeSmtp')} />
      <Field label={t('mail.publicUrl')} hint={t('mail.publicUrlLinks')}>
        <input className="input" type="url" autoComplete="off" placeholder="https://books.example.org" value={form.publicUrl} onChange={(e) => set({ publicUrl: e.target.value })} />
      </Field>
    </div>
  )
}

function GoogleFields({ form, saved, set }: FieldsProps) {
  const { t } = useTranslation()
  const redirect = redirectAddress(form.publicUrl, saved.googleCallbackPath)
  const elsewhere = redirect !== undefined && !redirect.startsWith(window.location.origin + '/')
  const sameClient = form.googleClientId.trim() === saved.googleClientId
  return (
    <>
      <div className="space-y-3 rounded-lg border border-line p-4 text-sm">
        <h3 className="font-semibold">{t('mail.once')}</h3>
        <ol className="list-decimal space-y-1 pl-5 muted">
          <li>{t('mail.step1')} <a className="link" href={GMAIL_API} target="_blank" rel="noreferrer">Google Cloud console</a></li>
          <li>{t('mail.step2')}</li>
          <li>{t('mail.step3')}</li>
        </ol>
        {redirect && <CopyField label={t('mail.redirect')} value={redirect} />}
      </div>
      <div className="grid gap-4 sm:grid-cols-2">
        <Field label={t('mail.publicUrl')} hint={elsewhere ? <span className="text-red-700 dark:text-red-400">{t('mail.elsewhere')}</span> : <>{t('mail.publicUrlHint')} {t('mail.publicUrlLinks')}</>}>
          <input className="input" type="url" autoComplete="off" placeholder="https://books.example.org" value={form.publicUrl} onChange={(e) => set({ publicUrl: e.target.value })} />
        </Field>
        <Field label={t('mail.clientId')}>
          <input className="input" autoComplete="off" autoCapitalize="none" spellCheck={false} value={form.googleClientId} onChange={(e) => set({ googleClientId: e.target.value })} />
        </Field>
        <Field
          label={t('mail.clientSecret')}
          hint={
            saved.googleSecretState === 'unreadable' && !form.googleClientSecret
              ? <span className="text-red-700 dark:text-red-400">{t('mail.unreadable')}</span>
              : sameClient && saved.googleSecretState === 'stored' && t('mail.keep')
          }
        >
          <input
            className="input"
            type="password"
            autoComplete="new-password"
            placeholder={sameClient && saved.googleSecretState === 'stored' ? t('mail.secretStored') : ''}
            value={form.googleClientSecret}
            onChange={(e) => set({ googleClientSecret: e.target.value })}
          />
        </Field>
        <SenderName form={form} set={set} />
        <MaxSize form={form} set={set} hint={t('mail.maxSizeGoogle')} />
      </div>
    </>
  )
}

function Connection({ saved }: { saved: MailSettings }) {
  const { t } = useTranslation()
  switch (saved.googleState) {
    case 'connected':
      return (
        <div className="flex items-start gap-2">
          <Check className="mt-0.5 h-4 w-4 shrink-0 text-green-700 dark:text-green-400" />
          <p className="min-w-0 break-words">
            <span className="text-green-700 dark:text-green-400">{t('mail.connected', { account: saved.googleAccount })}</span>
            <span className="block text-xs muted">{t('mail.connectedHint')}</span>
          </p>
        </div>
      )
    case 'notConnected':
      return null
    default:
      return (
        <div className="flex items-start gap-2 text-red-700 dark:text-red-400">
          <CircleAlert className="mt-0.5 h-4 w-4 shrink-0" />
          <p className="min-w-0 break-words">{saved.googleState === 'expired' ? t('mail.expired', { account: saved.googleAccount }) : t('mail.connectionUnreadable')}</p>
        </div>
      )
  }
}

function SenderName({ form, set }: Pick<FieldsProps, 'form' | 'set'>) {
  const { t } = useTranslation()
  return (
    <Field label={t('mail.senderName')}>
      <input className="input" autoComplete="off" maxLength={100} value={form.senderName} onChange={(e) => set({ senderName: e.target.value })} />
    </Field>
  )
}

function MaxSize({ form, set, hint }: Pick<FieldsProps, 'form' | 'set'> & { hint: string }) {
  const { t } = useTranslation()
  return (
    <Field label={t('mail.maxSize')} hint={hint}>
      <input className="input" type="number" min={1} max={50} value={form.maxAttachmentMb} onChange={(e) => set({ maxAttachmentMb: e.target.value })} />
    </Field>
  )
}

function Field({ label, hint, children }: { label: string; hint?: ReactNode; children: ReactNode }) {
  return (
    <label className="block min-w-0">
      <span className="label">{label}</span>
      {children}
      {hint && <span className="mt-1 block text-xs muted">{hint}</span>}
    </label>
  )
}

function Result({ value }: { value?: Outcome }) {
  return (
    <div role="status" className={clsx('min-w-0 text-sm break-words empty:hidden', value?.ok ? 'text-green-700 dark:text-green-400' : 'text-red-700 dark:text-red-400')}>
      {value?.text}
      {value?.detail && <span className="block text-xs muted">{value.detail}</span>}
    </div>
  )
}
