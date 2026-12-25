import { useEffect, useId, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery } from '@tanstack/react-query'
import clsx from 'clsx'
import { api } from '../api/client'
import type { NamedCount, Page } from '../api/types'

export interface Suggestion {
  key: string
  label: string
  hint?: string
}

interface Props {
  value: string
  onChange: (value: string) => void
  onPick: (option: Suggestion) => void
  label: string
  placeholder?: string
  maxLength?: number
  autoFocus?: boolean
}

/** Text field with a list of suggestions; the list is as wide as the nearest positioned parent. Enter picks, never submits. */
export function Suggest({ options, value, onChange, onPick, label, onFocusChange, ...input }: Props & { options: Suggestion[]; onFocusChange?: (focused: boolean) => void }) {
  const id = useId()
  const [open, setOpen] = useState(false)
  const [active, setActive] = useState(-1)
  const shown = open && options.length > 0
  const current = Math.min(active, options.length - 1)

  useEffect(() => {
    if (shown && current >= 0) document.getElementById(`${id}-${current}`)?.scrollIntoView({ block: 'nearest' })
  }, [id, shown, current])

  const pick = (o: Suggestion) => {
    onPick(o)
    setOpen(false)
    setActive(-1)
  }

  return (
    <>
      <input
        {...input}
        className="input min-w-0 flex-1"
        value={value}
        role="combobox"
        aria-label={label}
        aria-expanded={shown}
        aria-controls={id}
        aria-autocomplete="list"
        aria-activedescendant={shown && current >= 0 ? `${id}-${current}` : undefined}
        autoComplete="off"
        onChange={(e) => {
          onChange(e.target.value)
          setOpen(true)
          setActive(-1)
        }}
        onFocus={() => onFocusChange?.(true)}
        onBlur={() => {
          setOpen(false)
          onFocusChange?.(false)
        }}
        onKeyDown={(e) => {
          if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault()
            if (!shown) setOpen(true)
            else setActive((current + (e.key === 'ArrowDown' ? 1 : options.length + (current < 0 ? 0 : -1))) % options.length)
          } else if (e.key === 'Enter') {
            e.preventDefault()
            if (shown && current >= 0) pick(options[current])
          } else if (e.key === 'Escape' && shown) {
            e.stopPropagation()
            setOpen(false)
          }
        }}
      />
      {shown && (
        <ul id={id} role="listbox" aria-label={label} className="absolute inset-x-0 top-full z-20 mt-1 max-h-64 overflow-y-auto rounded-lg border border-line bg-surface shadow-xl">
          {options.map((o, i) => (
            <li
              key={o.key}
              id={`${id}-${i}`}
              role="option"
              aria-selected={i === current}
              className={clsx('flex cursor-pointer justify-between gap-3 px-3 py-2 text-sm hover:bg-accent-faint', i === current && 'bg-accent-faint')}
              // Keeps the focus in the field, whose blur would close the list before the click.
              onMouseDown={(e) => e.preventDefault()}
              onClick={() => pick(o)}
            >
              <span className="min-w-0">{o.label}</span>
              {o.hint && <span className="shrink-0 text-xs leading-5 muted">{o.hint}</span>}
            </li>
          ))}
        </ul>
      )}
    </>
  )
}

/** Suggests authors or series the user can see. */
export function NameSuggest({ kind, ...props }: Omit<Props, 'onPick'> & { kind: 'authors' | 'series' }) {
  const { t } = useTranslation()
  const [focused, setFocused] = useState(false)
  const [text, setText] = useState('')
  const typed = props.value.trim()
  useEffect(() => {
    const timer = setTimeout(() => setText(typed), 250)
    return () => clearTimeout(timer)
  }, [typed])
  const found = useQuery({
    queryKey: [kind, 'suggest', text],
    queryFn: () => api<Page<NamedCount>>(`/${kind}`, { query: { q: text, match: 'contains', pageSize: 8 } }),
    enabled: focused && text.length > 1,
  })
  const options = text.length > 1 && typed.length > 1
    ? (found.data?.items ?? []).filter((n) => n.name !== props.value).map((n) => ({ key: String(n.id), label: n.name, hint: t('common.count', { count: n.books }) }))
    : []
  return <Suggest {...props} options={options} onPick={(o) => props.onChange(o.label)} onFocusChange={setFocused} />
}
