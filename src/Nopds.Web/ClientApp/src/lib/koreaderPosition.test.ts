import { describe, expect, it } from 'vitest'
import { parseKoreaderPosition, resolveKoreaderPosition, toKoreaderPosition } from './koreaderPosition'

const chapter = (body: string) =>
  new DOMParser().parseFromString(`<html xmlns="http://www.w3.org/1999/xhtml"><head><title>x</title></head><body>${body}</body></html>`, 'application/xhtml+xml')

function rangeAt(doc: Document, text: string) {
  const walker = doc.createTreeWalker(doc.body, NodeFilter.SHOW_TEXT)
  while (walker.nextNode()) {
    const node = walker.currentNode as Text
    const at = node.data.indexOf(text)
    if (at < 0) continue
    const range = doc.createRange()
    range.setStart(node, at)
    return range
  }
  throw new Error(`"${text}" not found`)
}

const write = (body: string, text: string, index = 2) => toKoreaderPosition(index, rangeAt(chapter(body), text))

function read(body: string, position: string) {
  const range = resolveKoreaderPosition(chapter(body), parseKoreaderPosition(position)!)
  return range && (range.startContainer as Text).data.slice(range.startOffset)
}

describe('toKoreaderPosition', () => {
  it('counts elements by name and characters in the text', () => {
    expect(write('<h1>T</h1><div><p>One</p><h2>x</h2><p>Two words</p></div>', 'words')).toBe('/body/DocFragment[3]/body/div[1]/p[2]/text()[1].4')
  })

  it('collapses white space and counts characters, not UTF-16 units', () => {
    expect(write('<p>\n  a \n\t b 😀 end</p>', 'end')).toBe('/body/DocFragment[3]/body/p[1]/text()[1].7')
  })

  it('counts text nodes between elements', () => {
    expect(write('<p>one <i>two</i> three <b>x</b> four</p>', 'four')).toBe('/body/DocFragment[3]/body/p[1]/text()[3].1')
    expect(write('<p>one <i>two</i></p>', 'two')).toBe('/body/DocFragment[3]/body/p[1]/i[1]/text()[1].0')
  })

  it('falls back to the element when KOReader may number or measure the text differently', () => {
    expect(write('<p> <i>a</i> tail</p>', 'tail')).toBe('/body/DocFragment[3]/body/p[1]')
    expect(write('<pre>a\n  b</pre>', 'b')).toBe('/body/DocFragment[3]/body/pre[1]')
    expect(write('<p>a<![CDATA[b]]> <i/>tail</p>', 'tail')).toBe('/body/DocFragment[3]/body/p[1]')
    expect(write(`<p>${'x'.repeat(9000)}<i/>tail</p>`, 'tail')).toBe('/body/DocFragment[3]/body/p[1]')
  })

  it('stays inside the first text node KOReader makes of a very long text', () => {
    expect(write(`<p>${'x'.repeat(9000)}end</p>`, 'end')).toBe('/body/DocFragment[3]/body/p[1]/text()[1].7900')
  })

  it('points at images and out of SVG', () => {
    const doc = chapter('<p>a</p><div><img/><svg xmlns="http://www.w3.org/2000/svg"><g><text>pic</text></g></svg></div>')
    const range = doc.createRange()
    range.setStart(doc.querySelector('div')!, 0)
    expect(toKoreaderPosition(0, range)).toBe('/body/DocFragment[1]/body/div[1]/img[1]')
    expect(toKoreaderPosition(0, rangeAt(doc, 'pic'))).toBe('/body/DocFragment[1]/body/div[1]')
  })

  it('gives the page for fixed layouts and nothing for repaired HTML', () => {
    expect(toKoreaderPosition(4, null)).toBe('/body/DocFragment[5]/body')
    const html = new DOMParser().parseFromString('<p>text', 'text/html')
    expect(toKoreaderPosition(0, rangeAt(html, 'text'))).toBeUndefined()
  })
})

describe('parseKoreaderPosition', () => {
  it('reads what KOReader writes, with and without first indexes', () => {
    expect(parseKoreaderPosition('/body/DocFragment[13]/body/div/p[5]/text().7')).toEqual({ index: 12, steps: [{ name: 'div', n: 1 }, { name: 'p', n: 5 }], text: 1, offset: 7 })
    expect(parseKoreaderPosition('/body[1]/DocFragment[2]/body[1]/h1[1]')).toEqual({ index: 1, steps: [{ name: 'h1', n: 1 }], offset: 0 })
    expect(parseKoreaderPosition('/body/DocFragment[2].0')).toEqual({ index: 1, steps: [], offset: 0 })
  })

  it('rejects everything else', () => {
    for (const s of [undefined, '', '17', '/FictionBook/body/section[2]/p[1]/text().0', '/body/DocFragment[0]/body', '/body/DocFragment[2]/body/text()/p']) {
      expect(parseKoreaderPosition(s)).toBeUndefined()
    }
  })
})

describe('resolveKoreaderPosition', () => {
  const body = '\n<div>\n  <p>First  one</p>\n  <p>\n <i>Second</i> with\n  more text</p><p><img/></p></div>'

  it('finds text by collapsed offset', () => {
    expect(read(body, '/body/DocFragment[1]/body/div/p[1]/text().6')).toBe('one')
    expect(read(body, '/body/DocFragment[1]/body/div/p[2]/text().6')).toBe('more text')
  })

  it('goes to the text of an element, or to the next text after an image', () => {
    expect(read(body, '/body/DocFragment[1]/body/div/p[2]')).toBe('Second')
    expect(read(body, '/body/DocFragment[1]/body')).toBe('First  one')
    expect(read(`${body}<p>after</p>`, '/body/DocFragment[1]/body/div/p[3]/img')).toBe('after')
  })

  it('gives up when the element does not exist, so the percentage is used', () => {
    expect(read(body, '/body/DocFragment[1]/body/div/p[9]/text().0')).toBeUndefined()
    expect(read('<p><img/></p>', '/body/DocFragment[1]/body/p')).toBeUndefined()
  })

  it('survives a round trip', () => {
    const text = '<div><p>A <b>bold</b> move,\n   then 😀 rest</p></div>'
    for (const word of ['A ', 'bold', 'move', 'then', 'rest']) expect(read(text, write(text, word, 0)!)).toMatch(new RegExp(`^${word}`))
  })
})
