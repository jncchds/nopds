import type { BookMark } from '../api/types'

/** Text that stays text in Markdown and cannot bring in HTML. */
export function escapeMarkdown(text: string): string {
  return text
    // Leading spaces would make a code block, two at the end a line break.
    .replace(/^[^\S\n]+|[^\S\n]+$/gm, '')
    .replace(/[\\`*_{}[\]<>#|~$&!]/g, (c) => '\\' + c)
    .replace(/^[-+=]/gm, (c) => '\\' + c)
    .replace(/^(\d+)([.)])/gm, '$1\\$2')
}

const quoted = (text: string) => escapeMarkdown(text).split('\n').map((line) => (line ? `> ${line}` : '>')).join('\n>\n')
const oneLine = (text: string) => escapeMarkdown(text.replace(/\s+/g, ' '))

/**
 * The book's highlights with their notes, by chapter, in the given order.
 * `details` is the line below a passage, such as "9% · yellow · 23 Dec 2026".
 */
export function marksToMarkdown(title: string, authors: string[], marks: BookMark[], details: (mark: BookMark) => string): string {
  const out = [`# ${oneLine(title)}`]
  if (authors.length) out.push(oneLine(authors.join(', ')))
  let chapter: string | undefined
  for (const mark of marks) {
    if (mark.kind !== 'highlight' || !mark.quote) continue
    if (mark.chapter && mark.chapter !== chapter) {
      chapter = mark.chapter
      out.push(`## ${oneLine(chapter)}`)
    }
    out.push(quoted(mark.quote))
    // Single line breaks in a note are kept.
    if (mark.note) out.push(escapeMarkdown(mark.note).replace(/([^\n])\n(?!\n)/g, '$1  \n'))
    out.push(`*${oneLine(details(mark))}*`)
  }
  return out.join('\n\n') + '\n'
}

/** A file name every system accepts. */
export function exportFileName(title: string): string {
  // eslint-disable-next-line no-control-regex
  const name = title.replace(/[\u0000-\u001f\u007f<>:"/\\|?*]+/g, ' ').replace(/\s+/g, ' ').trim().slice(0, 120).replace(/[. ]+$/, '')
  return (name || 'book') + '.md'
}
