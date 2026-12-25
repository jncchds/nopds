# Release Notes

## v0.1.6 — 2026-12-25

- feat: reading progress moves both ways between the web reader and KOReader — the newest position wins, a book last read in KOReader opens at that place on the web, and EPUBs read on the web offer their exact place to KOReader
- fix: opening a book no longer overwrites its progress; only turning pages does
- fix: the last page turn is kept when the reader, tab or browser closes right after it
- feat: a reader tab left open does not overwrite newer progress from another device; it asks whether to go there or stay
- fix: arrow keys, Page Up/Down and space turn pages after a click in the book's text
- fix: progress and KOReader sync only touch books the user can see; copies of one file stay in step
- chore: .NET packages updated to 10.0.16 (security fixes); tests run on GitHub for branches and pull requests
- feat: search takes words from the title, authors and series in any order ("Cook Coma", "Кобзар Шевченко") on the web, in OPDS and in the Telegram bot; exact titles come first, then titles that start with the query
- feat: when nothing matches, search offers similar books, authors and series, marked as such, so small typos still find the book
- feat: language and format filters on the search and Books pages, kept in the URL; the search page shows how many books were found
- fix: with duplicates hidden, a filter shows the edition that matches it instead of dropping the book
- perf: lists with hidden duplicates load several times faster in big collections
- note: the first start after this update prepares the search index, about two minutes for 500 000 books
- feat: PDFs show their real title, authors, language and year, and their first page as the cover — on the web and in OPDS; useless metadata ("Microsoft Word - Document1") is ignored in favor of the file name
- feat: PDFs open in the web reader — contents, zoom with fit to width, selectable text, page turning by keys, buttons and swipes, dark pages in the dark theme; big files load only the parts being read
- feat: the page of a PDF is saved and syncs with KOReader both ways
- note: the first scan after this update reads the PDFs already in the library once more to pick up titles and authors
- feat: correct a book's title, authors, series, genres, language, date, annotation and cover from its page — admins for every book, uploaders for their own uploads; each field can go back to the file's value
- feat: corrections survive rescans, changed files and books that disappear and return, and are used by search, duplicates, OPDS, the Telegram bot and converted downloads; book files and original downloads stay as they are
- note: corrections are kept in the database and uploaded covers in `custom-covers` in the data folder; include both in backups
- fix: OPDS and the web API no longer tell the names of authors, series and genres that only have books the caller may not see
- feat: read status for every book — want to read, reading, finished — set on its page or card; reading on the web or in KOReader moves it by itself, and an old position synced late does not undo a status you chose
- feat: private shelves with your own names and order; make one while adding a book, remove many books at once; "My bookshelf" is now "History" on the new **My shelves** page, at its old address
- feat: OPDS 1.2 and 2.0 feeds for each status and shelf, for signed-in readers and personal feed links; the old bookshelf feed stays
- feat: a "want to read" button on book cards in the Telegram bot
- feat: "continue reading" lists the books with the status "reading"
- note: existing reading positions become statuses on the first start after this update; books only opened or downloaded get none
- feat: reader appearance — font (the book's, serif or sans), size, line spacing, margins, line width, alignment, pages or continuous scrolling, and a light, sepia or dark theme of its own; kept on the device
- feat: bookmarks in every format, and highlights in four colors with notes in all but PDF and CBZ; private to each user, kept when the history is cleared, shown again if a changed book still has the passage and listed as "not found in this copy" if not
- feat: export of a book's highlights and notes as a Markdown file
- feat: search inside a book, PDFs included, with next and previous match
- feat: keyboard shortcuts in the reader for search, bookmarks, marks, contents and appearance
- fix: books can no longer run scripts in the web reader or load anything from other sites; pages are sent with a Content-Security-Policy
- perf: books with very long chapters, such as some MOBI files, open in seconds instead of up to 40
- feat: send books to a Kindle or another e-reader by mail, from the book page and the Telegram bot; FB2, DOCX and ODT go as EPUB, and the page says when a book is on its way, sent, or why not
- feat: mail settings for admins — a mail server (SMTP), or a Google account connected with OAuth that may only send — with a test mail; nothing about sending is shown while mail is not set up
- feat: every user's own e-reader address, with the sender address to approve at Amazon
- note: mail passwords and Google connections are encrypted with the keys in `keys` in the data folder; include it in backups
- feat: follow authors and series from their pages or the Telegram bot; the new **Following** page lists new books, with a count in the menu and on the home page until you have seen them, and OPDS has a feed of them
- feat: be told about new books by the Telegram bot, by mail, or both — one message for all of them, mail at most once a day to an address confirmed with a code, with a link that stops it without signing in; both are off until chosen
- note: mails about new books need the address of the library in the mail settings, also for a mail server (SMTP)

## v0.1.5 — 2026-10-16

- feat: upload books through the Telegram bot — linked users send a book file in a private chat and it lands in the upload library with the same checks as web uploads (accepted types, size limit, owner recorded before the file is visible); the reply offers a button to make the book private or public again
- feat: bot uploads are capped at Telegram's 20 MB bot download limit, a 2-minute download timeout and 30 files per user per 10 minutes; unlinked, unapproved or locked accounts cannot upload
- refactor: web and bot uploads share one `BookUploader`, which also cuts off any upload stream at `Nopds__UploadMaxMegabytes`

## v0.1.4 — 2026-09-30

- feat: link Telegram from **Settings** — a one-time deep link (`t.me/<bot>?start=…`, with a QR code for phones, valid 15 minutes) binds the Telegram account by its numeric id, so accounts without a Telegram user name work; the page confirms as soon as the bot has linked it, and **Unlink** removes the link
- feat: the typed Telegram user name field is gone; existing user-name links keep working and switch to the id on the first message to the bot
- feat: the admin user list shows linked Telegram accounts, and `/api/config` exposes the running bot's user name (the Telegram section appears only while the bot runs or an account is linked)

## v0.1.3 — 2026-09-30

- feat: optional upload library — set `Nopds__UploadPath` and a library for that folder is created (scanned, tracked and browsable like any other); every signed-in user can upload books from the new **Upload** page, including users restricted to other libraries
- feat: uploaded books are public by default and can be made private at upload time or later (upload page, book page); private books are visible only to the uploader and admins everywhere — web app, OPDS, downloads, covers and the Telegram bot
- feat: books the scanner finds in the upload folder without an uploader (copied in by hand, or there before uploads were enabled) become public uploads of the first user, who can then manage their privacy
- feat: when a scan finds an uploaded file missing, its book is hidden rather than removed, so owner and privacy survive a remount; the upload list marks it as missing
- feat: docker-compose offers a bind mount for `/uploads` so uploaded books live outside the container; `Nopds__UploadMaxMegabytes` (default 200) caps one upload
- feat: split download button on book pages and list cards — the main part downloads the preferred format (converting when possible, otherwise the book's own format); the arrow lists the original, its ZIP and every conversion target
- feat: per-user **Download format** preference in Settings (default FB2, or the book's own format); `/api/config` exposes the conversion map

## v0.1.2 — 2026-09-28

- feat: built-in EPUB converters for DOCX, ODT, RTF, TXT (encoding and chapter detection) and HTML alongside FB2 — headings become chapters, formatting, lists, tables, links, images and footnotes are kept; catalog metadata fills in what the file lacks
- feat: conversions chain along the shortest route through built-in and external steps (e.g. DOCX → EPUB → AZW3 with a single `epub → azw3` tool); the "Built-in converters" setting replaces the FB2-only toggle (`builtIn`, on by default)
- feat: the web reader opens DOCX, ODT, RTF, TXT and HTML books through their EPUB conversion
- feat: the scanner reads title, authors, language and year from DOCX, ODT, RTF and HTML files; ODT is indexed by default in new libraries
- fix: an expired web session no longer pops the browser's native Basic-auth dialog; the web API stops advertising `WWW-Authenticate: Basic` (only `/opds` feeds do), so the app refreshes its token silently

## v0.1.1 — 2026-09-28

- fix: scanning an INPX index that lists the same book more than once (or a ZIP with a repeated entry name) no longer fails whole write batches with `duplicate key … ix_books_library_id_rel_path_entry_name`; repeats are skipped and counted in one log line
- feat: single sign-on with Authentik (any OpenID Connect provider) via `Nopds__Oidc__*`; users are created on first sign-in and wait for admin approval (switchable in Settings → Single sign-on); pending accounts are blocked everywhere (web, OPDS, KOReader sync, Telegram) and SSO users can set a local password for e-reader Basic auth
- feat: `Nopds__AdminForce=true` repairs the main admin on start — creates `Nopds__AdminUser` if missing, resets its password to `Nopds__AdminPassword` (ending its sessions only when the password actually changed) and restores admin rights, approval and unlock

## v0.1.0 — 2026-09-28

- feat: first public release — library scanning (FB2, EPUB, MOBI/AZW3, PDF, DJVU, CBZ, ZIP archives, INPX), OPDS catalog compatible with SimpleOPDS URLs, React web app with in-browser reader, FB2 → EPUB conversion, KOReader sync, optional Telegram bot
- ci: GitHub Actions workflow runs the tests, then builds a multi-arch (amd64 + arm64) image and pushes it to Docker Hub as `jncchds/nopds` tagged `latest`, the version and `sha-<commit>`; the Docker Hub description is synced from the README
- build: `VERSION` at the repo root is the single source of truth for the app version (assembly version, UI, image tags)
