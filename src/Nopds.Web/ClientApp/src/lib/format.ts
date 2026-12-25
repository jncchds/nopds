export function formatSize(bytes: number) {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`
}

export function formatDate(iso: string | undefined, lang: string) {
  if (!iso) return ''
  const d = new Date(iso)
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleDateString(lang, { year: 'numeric', month: 'short', day: 'numeric' })
}

export function formatDateTime(iso: string | undefined, lang: string) {
  if (!iso) return ''
  const d = new Date(iso)
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleString(lang, { dateStyle: 'medium', timeStyle: 'short' })
}

/** "Last First Middle" → "First Middle Last" for display. */
export function displayName(lastFirst: string) {
  const parts = lastFirst.split(' ').filter(Boolean)
  return parts.length > 1 ? `${parts.slice(1).join(' ')} ${parts[0]}` : lastFirst
}

/** Formats the reader opens directly: PDF with pdf.js, the others with foliate-js. */
const NATIVE_READER_FORMATS = ['epub', 'kepub', 'fb2', 'mobi', 'azw', 'azw3', 'cbz', 'pdf']

/**
 * How the reader opens a book: the file itself, the server's EPUB conversion of it (DOCX, RTF, TXT, ...;
 * `conversions` comes from the site config), or not at all.
 */
export function readerSource(format: string, conversions: readonly string[]): 'native' | 'epub' | undefined {
  const f = format.toLowerCase()
  if (NATIVE_READER_FORMATS.includes(f)) return 'native'
  return conversions.includes(f) ? 'epub' : undefined
}

/** "uk" → "Ukrainian" in the interface language; codes the browser does not know stay as they are. */
export function languageName(code: string, uiLanguage: string) {
  try {
    const name = new Intl.DisplayNames([uiLanguage], { type: 'language' }).of(code) ?? code
    return name === code ? code : name.charAt(0).toLocaleUpperCase(uiLanguage) + name.slice(1)
  } catch {
    return code
  }
}
