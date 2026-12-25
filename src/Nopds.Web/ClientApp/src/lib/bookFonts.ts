import literata from '@fontsource-variable/literata/index.css?inline'
import inter from '@fontsource-variable/inter/index.css?inline'

export type AppFont = 'serif' | 'sans'
const SHEETS: Record<AppFont, string> = { serif: literata, sans: inter }
const URLS = /url\((['"]?)([^'")]+)\1\)/g

const ready = new Map<AppFont, Promise<string>>()

/**
 * `@font-face` rules of one of the app's fonts for a book's own document. That document's requests do not go through the
 * service worker, so without a connection it could not load the files itself: the app does, and passes them on.
 */
export function bookFont(font: AppFont): Promise<string> {
  let css = ready.get(font)
  if (!css) {
    css = load(SHEETS[font])
    ready.set(font, css)
    // Another try the next time the font is chosen.
    css.catch(() => ready.delete(font))
  }
  return css
}

async function load(sheet: string): Promise<string> {
  const files = [...new Set([...sheet.matchAll(URLS)].map((m) => m[2]))]
  const passed = new Map(await Promise.all(files.map(async (file) => {
    const response = await fetch(file)
    if (!response.ok) throw new Error(`${file}: ${response.status}`)
    return [file, URL.createObjectURL(await response.blob())] as const
  })))
  return sheet.replace(URLS, (_, _quote: string, file: string) => `url("${passed.get(file)}")`)
}
