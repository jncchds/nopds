import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import clsx from 'clsx'
import { Check, CircleAlert, Send } from 'lucide-react'
import type { useSendBook } from '../hooks/useSendBook'
import { formatSize } from '../lib/format'
import { sentAt } from '../lib/mail'
import { Spinner } from './ui'

type Sending = ReturnType<typeof useSendBook>

export function SendButton({ sending: { state, busy, click } }: { sending: Sending }) {
  const { t } = useTranslation()
  const again = !busy && state.kind === 'sent'
  const retry = !busy && state.kind === 'failed' && state.failure !== 'noAddress'
  return (
    // Not "disabled" while under way: that would take the keyboard focus away.
    <button
      type="button"
      className={clsx('btn-secondary', busy && 'cursor-default opacity-60')}
      onClick={() => !busy && click()}
      aria-disabled={busy}
      disabled={state.kind === 'tooLarge'}
    >
      {busy ? <Spinner className="h-4 w-4" /> : <Send className="h-4 w-4" />}
      {again ? t('send.again') : retry ? t('send.retry') : t('send.button')}
    </button>
  )
}

export function SendStatus({ sending: { state, busy } }: { sending: Sending }) {
  // Always there, so that screen readers announce what appears in it.
  return <div role="status" className="text-sm empty:hidden">{busy ? <Busy state={state} /> : <Outcome state={state} />}</div>
}

function Busy({ state }: { state: Sending['state'] }) {
  const { t } = useTranslation()
  return <p className="muted">{state.kind === 'busy' ? t('send.sending', { address: state.mail.address }) : t('common.loading')}</p>
}

function Outcome({ state }: { state: Sending['state'] }) {
  const { t, i18n } = useTranslation()
  switch (state.kind) {
    case 'sent':
      return (
        <Line icon={<Check className="mt-0.5 h-4 w-4 shrink-0" />} className="text-green-700 dark:text-green-400">
          {t('send.sent', { address: state.mail.address, format: state.mail.format.toUpperCase(), time: sentAt(state.mail.at, i18n.language) })}
          <span className="block text-xs muted">
            {t('send.wait')} <Link className="link" to="/settings#ereader">{t('send.checkSender')}</Link>
          </span>
        </Line>
      )
    case 'tooLarge':
      return <Line icon={<CircleAlert className="mt-0.5 h-4 w-4 shrink-0 muted" />}>{t('send.tooLarge', { size: formatSize(state.size), limit: formatSize(state.limit) })}</Line>
    case 'failed':
      if (state.failure === 'noAddress') {
        return (
          <Line icon={<CircleAlert className="mt-0.5 h-4 w-4 shrink-0 muted" />}>
            {t('send.noAddress')} <Link className="link" to="/settings#ereader">{t('send.addAddress')}</Link>
          </Line>
        )
      }
      return (
        <Line icon={<CircleAlert className="mt-0.5 h-4 w-4 shrink-0" />} className="text-red-700 dark:text-red-400">
          {state.failure === 'tooLarge' && state.size && state.limit
            ? t('send.tooLarge', { size: formatSize(state.size), limit: formatSize(state.limit) })
            : t('send.failed', { reason: t(`mailFailure.${state.failure}`) })}
        </Line>
      )
    default:
      return null
  }
}

function Line({ icon, className, children }: { icon: ReactNode; className?: string; children: ReactNode }) {
  return (
    <div className={clsx('flex items-start gap-2', className)}>
      {icon}
      <p className="min-w-0 break-words">{children}</p>
    </div>
  )
}
