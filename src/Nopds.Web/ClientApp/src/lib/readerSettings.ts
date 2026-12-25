/** The class with a theme's colors. Not plain `sepia`: Tailwind has a color filter of that name. */
export const themeClass = (theme: ReaderTheme) => (theme === 'sepia' ? 'theme-sepia' : theme)

export type ReaderTheme = 'app' | 'light' | 'sepia' | 'dark'
export type ShownTheme = Exclude<ReaderTheme, 'app'>

/** How books look in the reader, kept on this device. */
export interface ReaderSettings {
  theme: ReaderTheme
  /** 'book' leaves it to the book. */
  font: 'book' | 'serif' | 'sans'
  /** Percent. */
  size: number
  /** Null leaves it to the book. */
  spacing: number | null
  margins: 'narrow' | 'normal' | 'wide'
  /** Longest line. */
  width: 'short' | 'normal' | 'long'
  align: 'book' | 'left' | 'justify'
  flow: 'pages' | 'scroll'
}

export const SIZES = [70, 85, 100, 115, 130, 150, 175, 200]
export const SPACINGS = [null, 1.2, 1.3, 1.4, 1.5, 1.6, 1.8, 2]
export const DEFAULTS: ReaderSettings = {
  theme: 'app', font: 'book', size: 100, spacing: null, margins: 'normal', width: 'normal', align: 'book', flow: 'pages',
}

const KEY = 'nopds.reader'
/** Where the font size was kept before there were other settings. */
const OLD_SIZE_KEY = 'nopds.reader.font'

const CHOICES: { [K in keyof ReaderSettings]: readonly ReaderSettings[K][] } = {
  theme: ['app', 'light', 'sepia', 'dark'],
  font: ['book', 'serif', 'sans'],
  size: SIZES,
  spacing: SPACINGS,
  margins: ['narrow', 'normal', 'wide'],
  width: ['short', 'normal', 'long'],
  align: ['book', 'left', 'justify'],
  flow: ['pages', 'scroll'],
}

/** The saved settings; whatever is missing or unknown is the default. */
export function loadSettings(storage: Pick<Storage, 'getItem'> = localStorage): ReaderSettings {
  const settings: ReaderSettings = { ...DEFAULTS }
  try {
    const saved = JSON.parse(storage.getItem(KEY) ?? 'null') as Record<string, unknown> | null
    const values = saved && typeof saved === 'object' ? saved : { size: Number(storage.getItem(OLD_SIZE_KEY)) }
    for (const name of Object.keys(CHOICES) as (keyof ReaderSettings)[]) {
      if (name in values && (CHOICES[name] as readonly unknown[]).includes(values[name])) Object.assign(settings, { [name]: values[name] })
    }
  } catch {
    // Storage may be blocked or hold something else.
  }
  return settings
}

export function saveSettings(settings: ReaderSettings, storage: Pick<Storage, 'setItem'> = localStorage) {
  try {
    storage.setItem(KEY, JSON.stringify(settings))
  } catch {
    // They hold until the page closes.
  }
}

/** The neighbour of `value` in a list of steps. */
export function step<T>(steps: readonly T[], value: T, by: number): T {
  return steps[Math.min(steps.length - 1, Math.max(0, steps.indexOf(value) + by))]
}

const COLORS: Record<ShownTheme, { bg: string; fg: string; link: string; dark: boolean }> = {
  // As in index.css.
  light: { bg: '#f6f1e8', fg: '#2b2118', link: '#8f4f17', dark: false },
  sepia: { bg: '#efe0c4', fg: '#3f2e1b', link: '#874510', dark: false },
  dark: { bg: '#15110d', fg: '#ece2d2', link: '#d19a4f', dark: true },
}
const FONTS = { serif: "'Literata Variable', Literata, Georgia, serif", sans: "'Inter Variable', Inter, system-ui, sans-serif" }
const CODE = 'pre, pre *, code, code *, kbd, samp, tt'

/** Style sheets for the book's own document, before and after the book's: `fontFaces` declares the app's fonts there. */
export function bookStyles(settings: ReaderSettings, theme: ShownTheme, fontFaces: string): [string, string] {
  const { bg, fg, link, dark } = COLORS[theme]
  const rules = [
    `html { color-scheme: ${dark ? 'dark' : 'light'}; --theme-bg-color: ${bg}; background: ${bg} !important; font-size: ${settings.size}% !important; }`,
    `body { font-size: 1rem !important; }`,
  ]
  // A light page is what books are made for. On another one their own colors may not be readable.
  if (theme !== 'light') {
    rules.push(
      `body, body *:not(a, a *) { color: ${fg} !important; background-color: transparent !important; }`,
      `a, a * { color: ${link} !important; background-color: transparent !important; }`,
    )
  }
  if (settings.font !== 'book') {
    rules.unshift(fontFaces)
    rules.push(`body, body *:not(${CODE}) { font-family: ${FONTS[settings.font]} !important; }`)
  }
  if (settings.spacing) rules.push(`body, body *:not(${CODE}, sub, sup, ruby, rt) { line-height: ${settings.spacing} !important; }`)
  if (settings.align !== 'book') {
    const justify = settings.align === 'justify'
    // Centered text, such as titles and poems, stays; see keepCentered.
    rules.push(`body, :is(p, li, blockquote, dd):not([data-nopds-centered]) { text-align: ${justify ? 'justify' : 'start'} !important; hyphens: ${justify ? 'auto' : 'manual'} !important; }`)
  }
  return [`html { color: ${fg}; } body { line-height: 1.5; } a { color: ${link}; }`, rules.join('\n')]
}

/** Attributes of foliate's paginator. */
export function bookLayout({ margins, width, flow }: ReaderSettings): Record<string, string> {
  return {
    gap: { narrow: '3%', normal: '7%', wide: '14%' }[margins],
    margin: { narrow: '24px', normal: '48px', wide: '72px' }[margins],
    'max-inline-size': { short: '540px', normal: '720px', long: '960px' }[width],
    flow: flow === 'scroll' ? 'scrolled' : 'paginated',
  }
}
