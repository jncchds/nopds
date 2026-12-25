import { describe as group, expect, it, vi } from 'vitest'
import type { BookMark } from '../api/types'
import { findText, MAX_HITS, searchBook, type SearchState } from './bookSearch'
import { chapter, cut, describe, find, matches } from './markAnchor'
import { escapeMarkdown, exportFileName, marksToMarkdown } from './marksMarkdown'
import { readerCommand } from './readerKeys'
import { bookLayout, bookStyles, DEFAULTS, loadSettings, saveSettings, step, SIZES } from './readerSettings'
import { fold, offsetOf, passage, rangeOf, textMap } from './textMap'

const parse = (body: string) => new DOMParser().parseFromString(`<html><head><title>no</title></head><body>${body}</body></html>`, 'text/html')

group('text of a document', () => {
  it('separates blocks, joins inline elements and leaves scripts out', () => {
    const map = textMap(parse('<h1>One</h1><p>t<i>w</i>o</p>three<br>four<script>x</script><div>five</div>six'))
    expect(map.raw).toBe('One\ntwo\nthree\nfour\nfive\nsix')
  })

  it('goes from the DOM to offsets and back', () => {
    const doc = parse('<p>one <b>two</b></p><p>three</p>')
    const map = textMap(doc)
    const start = map.raw.indexOf('two')
    const range = rangeOf(map, start, map.raw.length)
    expect(range.startContainer.nodeValue).toBe('two')
    expect(range.toString()).toBe('twothree')
    expect(offsetOf(map, range.startContainer, 1)).toBe(start + 1)
    // Points in elements mean the text after them.
    expect(offsetOf(map, doc.body, 1)).toBe(map.raw.indexOf('three'))
    expect(offsetOf(map, doc.body, 2)).toBe(map.raw.length)
  })

  it('compares without case, kinds of quotes and typesetting', () => {
    expect(fold('  Об\u2019єм «За\u0301мок»  tele\u00adphone').text).toBe('об\'єм "замок" telephone')
    expect(fold('a b\n c', { spaces: false }).text).toBe('abc')
    expect(passage('x one \n\n  two\u00ad  x', 1, 14)).toBe('one\ntwo')
  })
})

group('search', () => {
  it('finds across elements, lines and case, up to the very end', () => {
    const map = textMap(parse('<p>An ap<i>ple</i>\n   PIE.</p><p>Other apple pie</p>'))
    const found = findText(map.raw, 'Apple  pie')
    expect(found.map((m) => [m.before, m.text, m.after])).toEqual([
      ['An ', 'apple PIE', '. Other apple pie'],
      ['An apple PIE. Other ', 'apple pie', ''],
    ])
    expect(rangeOf(map, found[1].start, found[1].end).toString()).toBe('apple pie')
    expect(findText(map.raw, ' ')).toEqual([])
    expect(findText(`${'x '.repeat(60)}needle${' y'.repeat(60)}`, 'needle')[0].before).toMatch(/^…(x )+$/)
  })

  const run = async (texts: (string | undefined | Error)[], signal = new AbortController().signal) => {
    const states: SearchState<number>[] = []
    await searchBook<number>({
      query: 'cat', sections: texts.length, signal, onChange: (s) => states.push(s),
      read: async (i) => {
        const raw = texts[i]
        if (raw instanceof Error) throw raw
        return raw === undefined ? undefined : { raw }
      },
      locate: (index) => ({ place: index }),
    })
    return states
  }

  it('goes on after an unreadable chapter and stops at the limit', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {})
    const end = (await run(['cat', new Error('broken'), undefined, 'a cat'])).at(-1)!
    warn.mockRestore()
    expect(end).toMatchObject({ running: false, failed: true, progress: 1, limited: false })
    expect(end.hits.map((h) => h.place)).toEqual([0, 3])
    const many = (await run(['cat '.repeat(MAX_HITS + 5), 'cat'])).at(-1)!
    expect([many.hits.length, many.limited, many.running]).toEqual([MAX_HITS, true, false])
    expect((await run(['cat '.repeat(MAX_HITS)])).at(-1)!.limited).toBe(false)
  })

  it('says nothing more once cancelled', async () => {
    const closed = new AbortController()
    closed.abort()
    expect(await run(['cat'], closed.signal)).toEqual([])
  })
})

group('finding marks again', () => {
  const old = textMap(parse('<p>First words. The cat sat on the mat, said Alice.</p><p>Then the cat sat again.</p>'))
  const mark = (text: string, from = 0) => {
    const start = old.raw.indexOf(text, from)
    return describe(old, rangeOf(old, start, start + text.length))
  }

  it('knows an unchanged place', () => {
    const start = old.raw.indexOf('sat on')
    const range = rangeOf(old, start, start + 10)
    const anchor = describe(old, range)
    expect(anchor).toMatchObject({ quote: 'sat on the', after: 'mat, said Alice.\nThen the cat sat again.' })
    expect(matches(chapter(old), anchor, range)).toBe(true)
    expect(matches(chapter(old), anchor, rangeOf(old, start + 1, start + 10))).toBe(false)
  })

  it('finds a passage in new markup, by its surroundings when it occurs twice', () => {
    const anchor = mark('cat sat', old.raw.indexOf('Then'))
    const now = textMap(parse('<h1>New</h1><div><span>First</span> words. The cat\nsat on the mat, said Alice.</div><div>Then the <em>cat</em> sat again.</div>'))
    const found = find(chapter(now), anchor)!
    expect(offsetOf(now, found.range.startContainer, found.range.startOffset)).toBe(now.raw.lastIndexOf('cat'))
    expect(found.range.toString()).toBe('cat sat')
  })

  it('leaves a lost passage, and a short one out of its surroundings, unplaced', () => {
    const now = chapter(textMap(parse('<p>Something else: a cat sat there.</p>')))
    expect(find(now, mark('on the mat'))).toBeUndefined()
    expect(find(now, mark('cat sat'))).toBeUndefined()
    expect(find(now, {})).toBeUndefined()
  })

  it('describes a place by the text that starts there', () => {
    const start = old.raw.indexOf('Then')
    const range = rangeOf(old, start, old.raw.length)
    const place = describe(old, range, true)
    expect(place).toMatchObject({ quote: 'Then the cat sat again.', after: undefined })
    expect(matches(chapter(old), place, range)).toBe(true)
    expect(cut('a😀', 2)).toBe('a')
  })
})

group('export', () => {
  const highlight = (over: Partial<BookMark>): BookMark =>
    ({ id: 1, kind: 'highlight', location: 'x', progress: 0.5, quote: 'q', color: 'yellow', createdAt: '', updatedAt: '', ...over })

  it('writes highlights and notes by chapter', () => {
    const text = marksToMarkdown('A *book*', ['Ann', 'Bob'], [
      highlight({ kind: 'bookmark', chapter: 'Zero' }),
      highlight({ chapter: 'One', quote: 'First\nSecond', note: 'my\nnote' }),
      highlight({ chapter: 'One' }),
      highlight({ chapter: 'Two' }),
    ], (m) => `${m.progress * 100}%`)
    expect(text).toBe('# A \\*book\\*\n\nAnn, Bob\n\n## One\n\n> First\n>\n> Second\n\nmy  \nnote\n\n*50%*\n\n> q\n\n*50%*\n\n## Two\n\n> q\n\n*50%*\n')
  })

  it('keeps markup in text as text', () => {
    expect(escapeMarkdown('<img src=x onerror=a()> [a](b) & `c`')).toBe('\\<img src=x onerror=a()\\> \\[a\\](b) \\& \\`c\\`')
    expect(escapeMarkdown('- a\n1. b\n   # c\n---\n===')).toBe('\\- a\n1\\. b\n\\# c\n\\---\n\\===')
    expect(exportFileName('a/b: "c"?..')).toBe('a b c.md')
    expect(exportFileName('??')).toBe('book.md')
  })
})

group('settings', () => {
  const storage = (values: Record<string, string>) => ({ getItem: (k: string) => values[k] ?? null, setItem: (k: string, v: string) => void (values[k] = v) })

  it('remembers, takes over the old font size and ignores nonsense', () => {
    const store = storage({ 'nopds.reader.font': '130' })
    expect(loadSettings(store)).toEqual({ ...DEFAULTS, size: 130 })
    saveSettings({ ...DEFAULTS, theme: 'sepia', spacing: 1.8 }, store)
    expect(loadSettings(store)).toEqual({ ...DEFAULTS, theme: 'sepia', spacing: 1.8 })
    expect(loadSettings(storage({ 'nopds.reader': '{"size":9999,"font":"x}</style>","flow":"scroll"}' }))).toEqual({ ...DEFAULTS, flow: 'scroll' })
    expect(loadSettings(storage({ 'nopds.reader': 'oops' }))).toEqual(DEFAULTS)
    expect([step(SIZES, 100, 1), step(SIZES, 200, 1), step(SIZES, 70, -1)]).toEqual([115, 200, 70])
  })

  it('leaves the book alone where nothing is chosen', () => {
    const plain = bookStyles(DEFAULTS, 'light', '@font-face{}')[1]
    for (const word of ['font-family', 'line-height', 'text-align', 'font-face']) expect(plain).not.toContain(word)
    const chosen = bookStyles({ ...DEFAULTS, font: 'serif', spacing: 1.6, align: 'justify' }, 'dark', '@font-face{}')[1]
    for (const word of ['Literata', 'line-height: 1.6', 'justify', '@font-face', 'color-scheme: dark']) expect(chosen).toContain(word)
    expect(bookLayout({ ...DEFAULTS, flow: 'scroll', width: 'short' })).toMatchObject({ flow: 'scrolled', 'max-inline-size': '540px' })
  })
})

group('shortcuts', () => {
  const press = (key: string, init: KeyboardEventInit = {}, html = '<p>x</p>') => {
    document.body.innerHTML = html
    let command: ReturnType<typeof readerCommand>
    document.body.addEventListener('keydown', (e) => { command = readerCommand(e) }, { once: true })
    document.body.firstElementChild!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init }))
    return command
  }

  it('knows its keys, on other layouts too', () => {
    expect(['/', 'b', 'm', 't', 'a', 'n', 'h', 'Escape', 'F3', 'x', 'ArrowLeft', ' '].map((k) => press(k))).toEqual(
      ['search', 'bookmark', 'marks', 'contents', 'appearance', 'next', 'selection', 'close', 'next', undefined, undefined, undefined])
    expect(press('и', { code: 'KeyB' })).toBe('bookmark')
    expect(press('N', { shiftKey: true })).toBe('previous')
    expect(press('f', { ctrlKey: true })).toBe('search')
  })

  it('stays out of typing and of other shortcuts', () => {
    for (const html of ['<input/>', '<textarea></textarea>']) {
      expect(['b', '/', 'n', 'F3'].map((k) => press(k, {}, html))).toEqual([undefined, undefined, undefined, undefined])
      expect(press('Escape', {}, html)).toBe('close')
    }
    expect([press('b', { ctrlKey: true }), press('a', { metaKey: true }), press('b', { repeat: true }), press('f')]).toEqual([undefined, undefined, undefined, undefined])
  })
})
