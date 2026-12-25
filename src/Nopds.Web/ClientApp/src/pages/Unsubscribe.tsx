import { useState } from 'react'
import { Link, useParams } from 'react-router'
import { useTranslation } from 'react-i18next'
import { api, ApiError } from '../api/client'
import { useConfig } from '../api/hooks'
import { Logo } from '../components/Logo'

/** Where the link in a mail about new books leads. Works without signing in; asks first, as mail scanners open links too. */
export default function Unsubscribe() {
  const { t } = useTranslation()
  const { token } = useParams()
  const title = useConfig().data?.title ?? '.NET OPDS'
  const [state, setState] = useState<'ask' | 'busy' | 'done' | 'unknown' | 'failed'>('ask')

  const stop = async () => {
    setState('busy')
    try {
      await api(`/unsubscribe/${encodeURIComponent(token ?? '')}`, { method: 'POST' })
      setState('done')
    } catch (error) {
      setState(error instanceof ApiError && error.status === 404 ? 'unknown' : 'failed')
    }
  }

  return (
    <div className="flex min-h-dvh items-center justify-center px-4">
      <div className="card w-full max-w-md space-y-4 p-6 text-center">
        <Logo className="mx-auto h-12 w-12" />
        <h1 className="text-xl font-semibold">{t(state === 'done' ? 'unsubscribe.done' : 'unsubscribe.title')}</h1>
        {state === 'unknown' ? (
          <p role="alert" className="text-sm text-danger">{t('unsubscribe.unknown')}</p>
        ) : (
          <p className="text-sm muted" role="status">{t(state === 'done' ? 'unsubscribe.doneHint' : 'unsubscribe.hint', { title })}</p>
        )}
        {state === 'failed' && <p role="alert" className="text-sm text-danger">{t('unsubscribe.failed')}</p>}
        {(state === 'ask' || state === 'busy' || state === 'failed') && (
          <button className="btn-primary" disabled={state === 'busy'} onClick={stop}>{t('unsubscribe.stop')}</button>
        )}
        {(state === 'done' || state === 'unknown') && <Link to="/settings#notices" className="btn-secondary">{t('unsubscribe.settings')}</Link>}
      </div>
    </div>
  )
}
