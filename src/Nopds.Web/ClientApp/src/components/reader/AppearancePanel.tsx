import type { ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Minus, Plus, X } from 'lucide-react'
import clsx from 'clsx'
import { themeClass, DEFAULTS, SIZES, SPACINGS, step, type ReaderSettings, type ReaderTheme } from '../../lib/readerSettings'

/** Header and frame of the panel: under its button, or at the bottom of a phone so that the text stays in view. */
export function AppearancePanel({ onClose, children }: { onClose: () => void; children: ReactNode }) {
  const { t } = useTranslation()
  return (
    <section
      role="dialog" aria-label={t('reader.appearance')} data-reader-panel
      className="absolute inset-x-0 bottom-0 z-20 max-h-[75%] overflow-y-auto rounded-t-2xl border-t border-line bg-surface p-4 pt-2 shadow-xl sm:inset-x-auto sm:top-1.5 sm:right-14 sm:bottom-auto sm:max-h-[calc(100%-12px)] sm:w-[21.5rem] sm:rounded-xl sm:border"
    >
      <div className="flex items-center font-semibold">
        <span className="flex-1">{t('reader.appearance')}</span>
        <button className="btn-ghost -mr-2 px-2" onClick={onClose} aria-label={t('reader.close')} data-autofocus><X className="h-5 w-5" /></button>
      </div>
      {children}
    </section>
  )
}

export function Row({ label, children }: { label?: string; children: ReactNode }) {
  return (
    <div className="mt-3 flex items-center gap-2.5" role="group" aria-label={label}>
      <span className="w-24 shrink-0 text-[13px] muted">{label}</span>
      {children}
    </div>
  )
}

export function Choice<T extends string>({ value, options, onChange }: { value: T; options: [T, string][]; onChange: (value: T) => void }) {
  return (
    <div className="flex min-w-0 flex-1 divide-x divide-line overflow-hidden rounded-md border border-line bg-input">
      {options.map(([v, label]) => (
        <button
          key={v} onClick={() => onChange(v)} aria-pressed={v === value}
          className={clsx('min-w-0 flex-1 px-1 py-1.5 text-[13px] -outline-offset-2', v === value ? 'bg-accent-faint font-semibold text-accent' : 'muted hover:text-fg')}
        >
          {label}
        </button>
      ))}
    </div>
  )
}

export function Stepper({ value, less, more, onLess, onMore }: { value: string; less: string; more: string; onLess?: () => void; onMore?: () => void }) {
  return (
    <div className="flex flex-1 items-center rounded-md border border-line bg-input">
      <button className="flex h-8 w-10 items-center justify-center muted hover:text-accent disabled:opacity-40" onClick={onLess} disabled={!onLess} aria-label={less}><Minus className="h-4 w-4" /></button>
      <span className="flex-1 text-center text-[13px] tabular-nums" aria-live="polite">{value}</span>
      <button className="flex h-8 w-10 items-center justify-center muted hover:text-accent disabled:opacity-40" onClick={onMore} disabled={!onMore} aria-label={more}><Plus className="h-4 w-4" /></button>
    </div>
  )
}

export function ThemeChoice({ value, onChange }: { value: ReaderTheme; onChange: (theme: ReaderTheme) => void }) {
  const { t } = useTranslation()
  const themes: [ReaderTheme, string][] = [
    ['app', t('reader.themeApp')], ['light', t('reader.themeLight')], ['sepia', t('reader.themeSepia')], ['dark', t('reader.themeDark')],
  ]
  return (
    <div className="mt-1 grid grid-cols-4 gap-2" role="group" aria-label={t('reader.theme')}>
      {themes.map(([theme, label]) => (
        <button
          key={theme} onClick={() => onChange(theme)} aria-pressed={theme === value}
          className={clsx(theme !== 'app' && themeClass(theme), 'flex h-12 min-w-0 flex-col items-center justify-center rounded-lg border border-line bg-bg text-xs leading-tight text-fg',
            theme === value && 'ring-2 ring-accent')}
          style={theme === 'app' ? { background: 'linear-gradient(120deg, #f6f1e8 50%, #15110d 50%)' } : undefined}
        >
          <span className="font-serif text-[15px] font-semibold" aria-hidden style={theme === 'app' ? { color: '#8f4f17' } : undefined}>A</span>
          <span className={clsx('max-w-full truncate px-1', theme === 'app' && 'rounded bg-[#fffcf6] text-[#2b2118]')}>{label}</span>
        </button>
      ))}
    </div>
  )
}

/** Everything that can be set for a book whose text flows. */
export function BookAppearance({ settings, onChange }: { settings: ReaderSettings; onChange: (settings: ReaderSettings) => void }) {
  const { t } = useTranslation()
  const set = (values: Partial<ReaderSettings>) => onChange({ ...settings, ...values })
  const own = t('reader.asBook')
  const steps = <K extends 'size' | 'spacing'>(name: K, list: readonly ReaderSettings[K][]) => {
    const go = (by: number) => {
      const next = step(list, settings[name], by)
      return next === settings[name] ? undefined : () => set({ [name]: next } as Partial<ReaderSettings>)
    }
    return { onLess: go(-1), onMore: go(1) }
  }
  return (
    <>
      <ThemeChoice value={settings.theme} onChange={(theme) => set({ theme })} />
      <Row label={t('reader.font')}>
        <Choice value={settings.font} onChange={(font) => set({ font })} options={[['book', own], ['serif', t('reader.serif')], ['sans', t('reader.sans')]]} />
      </Row>
      <Row label={t('reader.size')}>
        <Stepper value={`${settings.size}%`} less={t('reader.smaller')} more={t('reader.larger')} {...steps('size', SIZES)} />
      </Row>
      <Row label={t('reader.spacing')}>
        <Stepper value={settings.spacing ? String(settings.spacing) : own} less={t('reader.spacingLess')} more={t('reader.spacingMore')} {...steps('spacing', SPACINGS)} />
      </Row>
      <Row label={t('reader.margins')}>
        <Choice value={settings.margins} onChange={(margins) => set({ margins })} options={[['narrow', t('reader.narrow')], ['normal', t('reader.normal')], ['wide', t('reader.wide')]]} />
      </Row>
      <Row label={t('reader.width')}>
        <Choice value={settings.width} onChange={(width) => set({ width })} options={[['short', t('reader.short')], ['normal', t('reader.widthNormal')], ['long', t('reader.long')]]} />
      </Row>
      <Row label={t('reader.align')}>
        <Choice value={settings.align} onChange={(align) => set({ align })} options={[['book', own], ['left', t('reader.alignLeft')], ['justify', t('reader.alignJustify')]]} />
      </Row>
      <Row label={t('reader.layout')}>
        <Choice value={settings.flow} onChange={(flow) => set({ flow })} options={[['pages', t('reader.pages')], ['scroll', t('reader.scroll')]]} />
      </Row>
      <div className="mt-3 flex items-center justify-between text-xs muted">
        <span>{t('reader.onDevice')}</span>
        <button className="link text-[13px]" onClick={() => onChange(DEFAULTS)}>{t('reader.reset')}</button>
      </div>
    </>
  )
}
