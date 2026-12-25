# T6 report: reader comfort

Branch `task/06-reader`, on top of `improvements`. One migration: `20261225125833_BookMarks`. No new packages.

## Built

- **Appearance** (button Aa, key `a`): font (book, Literata, Inter), size, line spacing, margins, line width, alignment,
  pages or scrolling, theme (app, light, sepia, dark). Applied at once, kept in the browser. PDFs show theme, zoom and page
  colors only; CBZ the theme only.
- **Bookmarks** in all formats; **highlights with notes** in flowing books. Listed with chapter, percentage and date.
  Marks whose passage is gone stay in the list under "Not found in this copy".
- **Search** in flowing books and PDFs, with context, chapter, next/previous and stop.
- **Export** of highlights and notes as escaped Markdown, made in the browser.
- **Shortcuts**: `/` or Ctrl+F, `n`, `Shift+N`, `b`, `m`, `t`, `a`, `h`, Esc; none while typing. See the README.
- **Endpoints**: `GET/POST /api/v1/books/{id}/marks`, `PUT/DELETE /api/v1/books/{id}/marks/{markId}`. Signed-in users, own
  marks, visible books only; 1000 per book, quote 10 000 and note 5000 characters.
- **Security headers**: `nosniff` everywhere, Content-Security-Policy on HTML pages.

## Findings

- **Books could run scripts in the app's page.** In a test EPUB with the policy taken away, `onload`, SVG and `srcdoc`
  scripts ran and reached the app's window. foliate's frame needs `allow-scripts` together with `allow-same-origin`, so
  only the policy stops them. With it none ran, and an image from another address was blocked. Keep the header when
  putting another server in front.
- **Slow MOBI.** Cause: Chrome's first layout of a very long chapter directly in columns, one single pass. The same chapter
  laid out in scroll mode first changes to columns in under a second. Chapters over 200 KB now start that way and change to
  pages before they are shown. A generated MOBI with one 927 KB chapter, opened in the middle: 11 to 41 s before, 2 to 3 s
  after (4 s near the end). Why Chrome is so slow there was not found; the bare text in columns takes 0.15 s. The machine
  was short of memory while measuring, so the numbers vary.
- Requests from a book's frame do not go through the service worker, so the app loads the fonts and passes them on.
- Tailwind has a filter utility named `sepia`; the theme's class is `theme-sepia`.

## Tests

- Web: 65 vitest tests (settings, anchoring, search, export, shortcuts, fonts), type check, lint, `lint:i18n` in 4 languages.
- Server: `MarksTests` for access, limits, privacy and cleared history. The whole suite is green on GitHub.

## Checked at runtime (Chrome 158, scratch PostgreSQL)

- Every appearance setting in pages and scrolling, on FB2, TXT (converted) and MOBI: the passage stayed on the page, and
  nothing was sent to the server by settings or by resizing.
- Highlight, note, bookmark, reload, bigger font, list, delete, edit, export, search: FB2 in pages, TXT in scrolling, EPUB
  (Cyrillic) in pages. PDF: theme, zoom, search, bookmark, chapter.
- 390 px with touch: swipe, scrolling over a chapter's end and back, saving after scrolling, panels.
- Serif and sans offline; home, book, settings, admin and history pages without policy errors.

## Not checked

- Selecting by a real long press: headless Chrome selected nothing on a simulated one, so the script made the selection.
  The menu and everything after it were used by touch.
- Real phones, Safari and Firefox. In browsers without CSS custom highlights a PDF match is not colored; the page still opens.
- CBZ, DOCX and right-to-left books were not opened. The `h` key and the panels were not tried with a screen reader.
- In marks and search, the scripts used Chrome only and one user; privacy between users is covered by server tests.

## Decisions

- Own matcher for search instead of foliate's: that one took 0.8 s in one go for 900 KB, and its faster mode failed on a
  match at the end of a chapter. At most 500 matches are listed.
- Scrolling shows one chapter at a time, as foliate does; scrolling on at the end opens the next.
- Highlights in PDFs are out of scope and not offered.

## Open

- `npm audit` lists 17 known advisories (T9).
