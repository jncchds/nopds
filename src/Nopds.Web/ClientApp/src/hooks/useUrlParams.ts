import { useSearchParams } from 'react-router'

/** Page state kept in the URL; an empty value removes its parameter. */
export function useUrlParams() {
  const [params, setParams] = useSearchParams()
  const update = (patch: Record<string, string | undefined>) => {
    const next = new URLSearchParams(params)
    for (const [k, v] of Object.entries(patch)) {
      if (v) next.set(k, v)
      else next.delete(k)
    }
    setParams(next, { replace: true })
  }
  return [params, update] as const
}

/** Language and format narrowing a list of books, kept in the URL. */
export function useBookFilters() {
  const [params, update] = useUrlParams()
  const language = params.get('language') || undefined
  const format = params.get('format') || undefined
  return { language, format, active: !!(language || format), update }
}
