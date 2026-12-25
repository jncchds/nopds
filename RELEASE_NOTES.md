# Release Notes

## v0.1.6 — 2026-12-26

**Update soon: this version closes a security hole.** In all earlier versions a book could run scripts in the web reader and act with the account of whoever opened it. Books can no longer run scripts or load anything from other sites. If you use a reverse proxy, it must leave the `Content-Security-Policy` header as it is.

**Before updating**, make a backup ([how](README.md#backup-and-restore)); going back to 0.1.5 needs it. The first start prepares the search index and statuses, about two minutes for 500 000 books, and the first scan reads the PDFs once more.

- fix: books can no longer run scripts in the web reader or load anything from other sites; pages are sent with a Content-Security-Policy
- fix: OPDS and the web API no longer tell the names of authors, series and genres that only have books the caller may not see
- fix: a scan that finds the library folder empty, as when its drive is not mounted, fails and leaves the books alone; before, it removed them with everybody's reading data
- fix: opening many pages in a minute, or closing one while it loads, no longer signs you out
- chore: .NET and npm packages updated (security fixes)

Reading
- feat: reading progress moves both ways between the web reader and KOReader; the newest position wins, and a tab left open asks before it overwrites a newer one
- feat: PDFs open in the web reader, with contents, zoom, selectable text and dark pages; big files load only the parts being read
- feat: PDFs show their real title, authors, language and year, and their first page as the cover
- feat: bookmarks in every format, and highlights with notes in all but PDF and CBZ; private to each user, exported as Markdown
- feat: search inside a book, PDFs included, and keyboard shortcuts
- feat: reader appearance: font, size, spacing, margins, width, alignment, pages or scrolling, and a light, sepia or dark theme; kept on the device
- fix: opening a book no longer changes its progress, the last page turn before closing is kept, and page keys work after a click in the text
- perf: books with very long chapters open in seconds instead of up to 40

Finding and keeping books
- feat: search takes words from title, authors and series in any order and forgives small typos, on the web, in OPDS and in the Telegram bot; new language and format filters
- feat: read status (want to read, reading, finished) and private shelves, also as OPDS feeds; reading moves the status by itself; "My bookshelf" is now "History" under **My shelves**
- feat: follow authors and series; new books are listed on the web and in OPDS and, if you choose, told by Telegram or mail
- feat: correct a book's title, authors, series, genres, language, date, annotation and cover; corrections survive rescans and are used everywhere, book files stay as they are
- fix: with duplicates hidden, a filter shows the edition that matches it instead of dropping the book
- perf: lists with hidden duplicates load several times faster in big collections

Mail
- feat: send books to a Kindle or another e-reader, from the book page and the Telegram bot; appears once an admin has set up a mail server (SMTP) or a Google account
- note: mail passwords and Google connections are encrypted with the keys in `keys` in the data folder; mails about new books need the address of the library in the mail settings

Other
- feat: a "want to read" button on book cards in the Telegram bot
- fix: dialogs and the download menu work with the keyboard
- note: existing reading positions become statuses; books only opened or downloaded get none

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
