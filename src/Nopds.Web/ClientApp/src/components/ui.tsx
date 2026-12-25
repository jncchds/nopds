import { useEffect, useRef, useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Copy, Loader2 } from 'lucide-react'
import clsx from 'clsx'

export function Spinner({ className }: { className?: string }) {
  return <Loader2 className={clsx('animate-spin text-accent', className ?? 'h-6 w-6')} aria-hidden />
}

export function Loading() {
  const { t } = useTranslation()
  return (
    <div className="flex items-center justify-center gap-3 py-16 muted" role="status">
      <Spinner />
      <span>{t('common.loading')}</span>
    </div>
  )
}

export function ErrorBox({ error }: { error: unknown }) {
  const { t } = useTranslation()
  const message = error instanceof Error ? error.message : String(error)
  return (
    <div className="rounded-lg border border-red-300 bg-red-50 p-4 text-sm text-red-800 dark:border-red-900 dark:bg-red-950 dark:text-red-200" role="alert">
      <strong>{t('common.error')}:</strong> {message}
    </div>
  )
}

/** How many new things there are; screen readers get the words. */
export function CountBadge({ count }: { count: number }) {
  const { t } = useTranslation()
  return (
    <span className="inline-block min-w-[1.15rem] shrink-0 rounded-full bg-accent px-1.5 text-center text-[0.7rem] leading-[1.15rem] font-bold text-accent-contrast tabular-nums">
      <span aria-hidden>{count > 999 ? '999+' : count}</span>
      <span className="sr-only">{t('follows.newCount', { count })}</span>
    </span>
  )
}

export function Empty({ children }: { children?: ReactNode }) {
  const { t } = useTranslation()
  return <div className="py-16 text-center muted">{children ?? t('common.nothing')}</div>
}

export function PageTitle({ children, actions, subtitle }: { children: ReactNode; actions?: ReactNode; subtitle?: ReactNode }) {
  return (
    <div className="mb-6">
      <div className="flex flex-wrap items-center gap-3">
        <h1 className="min-w-0 text-[1.4rem] font-bold">{children}</h1>
        {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
      </div>
      {subtitle && <p className="mt-1 text-sm muted">{subtitle}</p>}
    </div>
  )
}

/** Calls onVisible when the sentinel scrolls into view (infinite lists). */
export function LoadMore({ onVisible, loading, hasMore }: { onVisible: () => void; loading: boolean; hasMore: boolean }) {
  const ref = useRef<HTMLDivElement>(null)
  const { t } = useTranslation()
  useEffect(() => {
    const el = ref.current
    if (!el || !hasMore) return
    const io = new IntersectionObserver((entries) => entries[0].isIntersecting && !loading && onVisible(), { rootMargin: '600px' })
    io.observe(el)
    return () => io.disconnect()
  }, [onVisible, loading, hasMore])
  if (!hasMore) return null
  return (
    <div ref={ref} className="flex justify-center py-6">
      {loading ? <Spinner /> : <button className="btn-secondary" onClick={onVisible}>{t('common.more')}</button>}
    </div>
  )
}

export function Toggle({ checked, onChange, label, hint }: { checked: boolean; onChange: (v: boolean) => void; label: ReactNode; hint?: ReactNode }) {
  return (
    <label className="flex cursor-pointer items-start gap-3 py-1.5">
      <input type="checkbox" className="mt-0.5 h-4 w-4 accent-accent" checked={checked} onChange={(e) => onChange(e.target.checked)} />
      <span>
        <span className="text-sm font-medium">{label}</span>
        {hint && <span className="block text-xs muted">{hint}</span>}
      </span>
    </label>
  )
}

export function Modal({ open, onClose, title, children }: { open: boolean; onClose: () => void; title: ReactNode; children: ReactNode }) {
  const { t } = useTranslation()
  const ref = useRef<HTMLDialogElement>(null)
  // A dialog removed while it is open does not give the focus back by itself.
  const [before] = useState(() => document.activeElement)
  useEffect(() => () => {
    if (before instanceof HTMLElement) before.focus({ preventScroll: true })
  }, [before])
  useEffect(() => {
    const d = ref.current
    if (!d) return
    if (open && !d.open) {
      d.showModal()
      // showModal focuses the first button, which is the one that closes.
      const body = d.querySelector('[data-modal-body]')
      body?.querySelector<HTMLElement>(':is(input, select, textarea, .btn-primary):not(:disabled)')?.focus()
    }
    if (!open && d.open) d.close()
  }, [open])
  return (
    <dialog
      ref={ref}
      onClose={onClose}
      onClick={(e) => e.target === ref.current && onClose()}
      className="m-auto w-[min(40rem,calc(100vw-2rem))] rounded-xl border border-line bg-surface p-0 text-fg shadow-xl backdrop:bg-black/40"
    >
      <div className="flex items-center justify-between border-b border-line px-5 py-3">
        <h2 className="font-semibold">{title}</h2>
        <button className="btn-ghost px-2 py-1" onClick={onClose} aria-label={t('reader.close')}>✕</button>
      </div>
      <div data-modal-body className="max-h-[75vh] overflow-y-auto p-5">{children}</div>
    </dialog>
  )
}

export function Section({ title, children, description, id }: { id?: string; title: string; description?: ReactNode; children: ReactNode }) {
  return (
    <section id={id} className="card scroll-mt-20 p-5">
      <h2 className="text-lg font-semibold">{title}</h2>
      {description && <p className="mt-1 mb-4 text-sm muted">{description}</p>}
      <div className={description ? '' : 'mt-4'}>{children}</div>
    </section>
  )
}

/** A value to copy elsewhere. */
export function CopyField({ value, label }: { value: string; label: string }) {
  const { t } = useTranslation()
  const [copied, setCopied] = useState(false)
  return (
    <label className="block">
      <span className="label">{label}</span>
      <div className="flex flex-wrap gap-2">
        <input className="input min-w-0 flex-1 basis-56 font-mono text-xs" readOnly value={value} onFocus={(e) => e.target.select()} />
        <button
          type="button"
          className="btn-secondary shrink-0"
          onClick={() => navigator.clipboard.writeText(value).then(() => { setCopied(true); setTimeout(() => setCopied(false), 1500) })}
        >
          <Copy className="h-4 w-4" /> {copied ? t('common.copied') : t('common.copy')}
        </button>
      </div>
    </label>
  )
}
