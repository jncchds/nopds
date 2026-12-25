# .NET OPDS by CHDS

A self-hosted e-book library server: scan your book folders, browse and read them in a modern web app, and serve them to e-readers over **OPDS**.

Built with **ASP.NET Core (.NET 10)**, **PostgreSQL** and a **React + TypeScript** single-page app, served together from one process.

> Inspired by [SimpleOPDS (sopds)](https://github.com/mitshel/sopds) by Dmitry Shelepnev. The OPDS URL layout is kept compatible, so existing reader bookmarks keep working.

<!-- Screenshot placeholder: add docs/screenshot.png and uncomment
![.NET OPDS](docs/screenshot.png)
-->

## Features

**Library**
- Multiple libraries, each with its own folder, schedule and scan options
- FB2, EPUB, MOBI/AZW3, PDF, DJVU, CBZ, TXT, RTF, DOC/DOCX
- Books inside ZIP archives, and **INPX** indexes (MyHomeLib/LibRusEc collections)
- **Incremental scanning**: unchanged files and archives are skipped (size + mtime); parsing runs in parallel with a batched single writer
- Cron schedule per library, optional **folder watching** (partial rescans of changed folders), live progress in the admin UI
- **Smart duplicates**: editions of the same work (normalized title + authors) collapse into one entry, with a preferred format order; optional content hashing for exact duplicates
- Soft or hard delete of books whose files disappear, with automatic restore
- Optional **upload library**: signed-in users upload books from the web app; uploads are public by default or private to the uploader (and admins) — also in OPDS and the Telegram bot
- **Metadata editing**: admins correct any book, uploaders their own uploads — title, authors, series, genres, language, date, annotation and cover. Corrections survive rescans, show up on the web, in search and in OPDS, and go into converted downloads; book files are never changed
- Covers extracted on demand (for PDF, the first page) and cached as WebP thumbnails

**Reading & downloads**
- In-browser reader for EPUB, FB2, MOBI/AZW3 and CBZ (foliate-js) and for PDF (pdf.js: contents, zoom, selectable text, dark pages; big files open without downloading whole), plus DOCX, ODT, RTF, TXT and HTML through on-the-fly EPUB conversion, with saved reading position
- Reader appearance for flowing books: font, size, line spacing, margins, line width, alignment, pages or continuous scrolling, and a light, sepia or dark theme; kept on the device, fonts included offline
- **Bookmarks** in every format and **highlights with notes** (all but PDF and CBZ), private to each user, listed with their chapter and exported as Markdown
- Search inside a book, PDFs included, and keyboard shortcuts for all of it
- Built-in **EPUB 3** converters for FB2, DOCX, ODT, RTF, TXT and HTML (no Java or Python tools), plus configurable external converters (e.g. `ebook-convert`, `kepubify`) that chain with them (DOCX → EPUB → AZW3), with an LRU cache
- Metadata (title, authors, language) read from PDF, DOCX, ODT, RTF and HTML files
- Downloads as original, zipped or converted, with real UTF-8 file names

**Clients**
- **OPDS 1.2** (Atom) and **OPDS 2.0** (JSON) catalogs: by folders, titles, authors, series, genres, new books, bookshelf, your statuses and shelves, search (OpenSearch), duplicate facets
- Readers authenticate with HTTP Basic or a **personal feed link** (`/opds/t/<token>/`) for apps without login support
- **KOReader progress sync** (kosync-compatible), both ways with the web reader for EPUB and PDF
- Optional **Telegram bot**: search, book cards, file delivery, book uploads; users link their Telegram account from **Settings** with a one-time deep link (QR code for linking from a phone), no Telegram user name needed
- Optional **Send to Kindle** (or any e-reader with a mail address), from the book page and the Telegram bot, through your mail server or a Google account; appears once an admin has set up mail

**Web app**
- Browse by alphabet (Cyrillic/Latin/digits), authors, series, genres, folders; search by words from title, author and series in any order, forgiving typos (the same on the web, in OPDS and in the Telegram bot); language and format filters
- **Read status** for every book (want to read, reading, finished), set by hand or by reading on the web and in KOReader, with "continue reading" on the home page
- Private **shelves** you name and order yourself, with any book on any number of them; the history of opened and downloaded books keeps itself
- **Follow** authors and series: new books are listed for you on the web and in OPDS, and if you want the Telegram bot or a mail tells you, one message for all of them
- UI in **Ukrainian, English, Polish, German**, following the system language by default (Russian and Belarusian fall back to Ukrainian, others to English)
- Light and dark themes, installable **PWA** with offline covers and recently opened books (PDFs up to 5 MB)
- Admin: libraries (with a server folder picker), scans, settings, users with per-library access, logs

**Security**
- JWT access tokens (short-lived, in memory) plus rotating refresh tokens in an httpOnly cookie, with reuse detection
- ASP.NET Identity password hashing, lockout, rate-limited login
- Optional **single sign-on** with Authentik (or any OpenID Connect provider): accounts are created on first sign-in and, by default, wait for admin approval

## Quick start (Docker)

```bash
git clone https://github.com/jncchds/nopds.git
cd nopds
NOPDS_BOOKS=/path/to/your/books NOPDS_ADMIN_PASSWORD=choose-a-password docker compose up -d --build
```

Open <http://localhost:8080>, sign in as `admin`, go to **Administration → Libraries → Add library** and choose `/books` (the folder mounted from `NOPDS_BOOKS`). Start a scan.

The compose file runs two containers:

| Service    | Purpose                                                                    |
|------------|----------------------------------------------------------------------------|
| `nopds`    | Web app, API, OPDS, scanner, bot. Data (keys, logs, cache) in the `nopds-data` volume |
| `postgres` | PostgreSQL 17, data in the `nopds-db` volume                                |

Mount more folders (read-only) in `docker-compose.yml` to add more libraries.

## Connecting readers

| Client                     | URL                                                          |
|----------------------------|--------------------------------------------------------------|
| OPDS 1.2 with login        | `http://<host>:8080/opds/`                                   |
| OPDS 1.2 personal link     | `http://<host>:8080/opds/t/<token>/` (see **Settings**, also as QR code) |
| OPDS 2.0                   | `http://<host>:8080/opds/v2/` or `…/opds/t/<token>/v2/`      |
| One library only           | add `l/<libraryId>/`, e.g. `/opds/l/2/`                      |
| KOReader progress sync     | Custom sync server `http://<host>:8080/kosync`, your user name and the sync password set in **Settings** |

Any OPDS 1.2 client should work (KOReader, Moon+ Reader, FBReader, Librera, …); OPDS 2.0 is supported by newer apps such as Thorium and Readest.

### Read status and shelves

Set a status or put a book on shelves from its page or card. Reading changes the status too:

- The first position saved in a book, or one further on than the last, makes it "reading"; the end makes it "finished". Opening or downloading a book changes nothing.
- A status you chose stays when a device sends an old position again, or a newer one from before it synced. Reading on after that counts as reading again.
- Removing a book from the history also ends its "reading" status; "want to read", "finished" and shelves stay.

Up to 100 shelves with 5000 books each. Statuses and shelves are visible only to their owner; books you lose access to
disappear from them and return with the access. In OPDS they are under **My shelves** (`/opds/shelves/`, `/opds/v2/shelves/`)
for signed-in readers and personal feed links. In the Telegram bot, a book's card has a button for "want to read".

### Following authors and series

Press **Follow** on the page of an author or series, or in the Telegram bot. **Following** then lists the books that came in
since, with a count until you have seen them; OPDS has the same list under **My shelves**. Up to 500 per user, visible only to
their owner.

- New is a book you can see, added after you started to follow. Moved, renamed, changed or returning files are not new, nor is
  another copy or format of a book you had already.
- When a correction adds an author you follow to a book, that is new only if the book itself came in after you started to
  follow and in the last 7 days. The same goes for a private upload made public. When a correction replaces an author or
  series by another name, you follow the new name too.
- Under **Settings** you can choose to be told by Telegram (linked accounts), by mail, or both; both are off at first. The mail
  goes to an address you confirm with a code, at most once a day, and has a link that stops it without signing in.
- Mails need **Address of this library** in the mail settings, as their links lead there.

### Shortcuts in the web reader

| Key | |
|---|---|
| ← → Page Up/Down Space | Turn pages |
| `/` or Ctrl+F | Search in the book; `n` and `Shift+N` go through the matches |
| `b` / `m` / `t` | Bookmark this page / marks / contents |
| `a` | Appearance |
| `h` | Go to the menu of the selected text |
| Esc | Close what is open |

### Progress between the web reader and KOReader

The newest position wins, on whichever device it was made. KOReader finds a book by its file, so sync works for the
original file downloaded from this server, with KOReader's document matching set to **Binary**.

- From KOReader to the web: every format the web reader opens. EPUBs open at the same paragraph, other formats at the same percentage.
- From the web to KOReader: EPUB only, because KOReader needs an exact place it can find in its own copy. In other formats, and in
  EPUBs with broken markup, web progress stays on the web.
- Converted downloads are different files, so KOReader progress in them is not linked to the book.

## Configuration

Host settings come from `appsettings.json` or environment variables (`__` separates sections):

| Setting                         | Default                   | Description                                        |
|---------------------------------|---------------------------|----------------------------------------------------|
| `ConnectionStrings__Nopds`      | local PostgreSQL          | Npgsql connection string                           |
| `Nopds__DataDir`                | `data`                    | Signing keys, data-protection keys, logs, uploaded covers |
| `Nopds__CacheDir`               | `data/cache`              | Covers, thumbnails, converted books               |
| `Nopds__AdminUser` / `Nopds__AdminPassword` | `admin` / –   | First admin, created only when no users exist     |
| `Nopds__AdminForce`             | `false`                   | Recovery: on every start, create `AdminUser` if missing, reset its password to `AdminPassword`, restore admin rights, approve and unlock it |
| `Nopds__AutoMigrate`            | `true`                    | Apply database migrations on start                |
| `Nopds__Jwt__Key`               | generated                 | HMAC key (≥ 32 bytes); generated into `DataDir` when empty |
| `Nopds__Jwt__AccessTokenMinutes`| `15`                      | Access token lifetime                              |
| `Nopds__Jwt__RefreshTokenDays`  | `30`                      | Refresh token lifetime                             |
| `Nopds__Oidc__Authority`        | –                         | OpenID Connect issuer URL; single sign-on is off when empty |
| `Nopds__Oidc__ClientId` / `Nopds__Oidc__ClientSecret` | –   | OAuth2 client credentials                          |
| `Nopds__Oidc__DisplayName`      | `Authentik`               | Provider name on the login button                  |
| `Nopds__Oidc__Scopes__0…`       | `openid profile email`    | Requested scopes                                   |
| `Nopds__UploadPath`             | –                         | Folder of the upload library; uploading is off when empty (see below) |
| `Nopds__UploadMaxMegabytes`     | `200`                     | Largest accepted upload (all files of one upload together) |

Everything else (site title, public/private access, page sizes, duplicate handling, covers, converters, Telegram bot, mail, SSO approval) is edited at runtime in **Administration → Settings**. Library options (extensions, ZIP code page, INPX, schedule, watching, soft delete, hashing) are per library.

Behind a reverse proxy, forward `X-Forwarded-Proto` and `X-Forwarded-Host` so OPDS links use the public address.

### Upload library

Set `Nopds__UploadPath` to let users add books themselves. On start a library for that folder is created (named *Uploads*) and scanned, tracked and browsed like any other; every signed-in user can open it and upload to it from the **Upload** page, whatever their per-library access.

- Uploads are **public** by default. The uploader can mark a book **private** when uploading or later (upload page or book page); private books are shown only to the uploader and admins — in the web app, OPDS feeds, downloads and the Telegram bot. Admins can change the privacy of any upload.
- Files placed in the folder by other means (copied in by hand, or there before uploads were enabled) are treated as public uploads of the **first user** (the oldest account, normally the main admin) on the next scan.
- When a scan finds an uploaded file missing, the book is **hidden**, not removed, so its owner and privacy come back with the file.
- With the Telegram bot running, users with a **linked** Telegram account can also upload by sending a book file to the bot in a private chat. The same checks apply as on the web (accepted types, `Nopds__UploadMaxMegabytes`), plus Telegram's own 20 MB download limit for bots and a limit of 30 files per user per 10 minutes. Bot uploads are public; the reply has a button to make the book private (and back).
- The folder must be writable. In Docker, bind it to a host folder so books survive container rebuilds — uncomment both lines in `docker-compose.yml`:

  ```yaml
  environment:
    Nopds__UploadPath: "/uploads"
  volumes:
    - ${NOPDS_UPLOADS:-./uploads}:/uploads
  ```

  The container runs as UID 1654, so give it the host folder: `mkdir -p uploads && sudo chown 1654 uploads`.
- Removing `Nopds__UploadPath` turns uploading off; the library stays as a regular one and private books stay private.

### Mail and Send to Kindle

Set up mail in **Administration → Settings → Mail**. Until it is complete and switched on, users see nothing about it; no restart is needed either way. **Send test** tries what is entered and shows the server's answer. Passwords, client secrets and Google connections are stored encrypted with the keys in `keys` inside `Nopds__DataDir` and are never shown again. Keep that folder in backups: without it they have to be entered again.

**Mail server (SMTP)**: server, port, STARTTLS or TLS, user name, password and sender address. Certificates are always checked. A Gmail account works with `smtp.gmail.com`, port 587, STARTTLS and an [app password](https://support.google.com/accounts/answer/185833).

**Google account**: sends through the Gmail API without a password. The library asks only for the permission to send (`gmail.send`); it can't read the mailbox.

1. In the [Google Cloud console](https://console.cloud.google.com/apis/library/gmail.googleapis.com) make a project and turn on the **Gmail API**.
2. Set up the consent screen and **publish** the app. While it is in "Testing", Google ends the connection after 7 days. An app for your own use needs no verification by Google; its sign-in page then warns about an unverified app, which you can click through. With Google Workspace, choose the user type *Internal* instead.
3. Make an OAuth client of the type **Web application** with the redirect address shown in the mail settings: `https://<your-nopds-host>/api/v1/admin/mail/google/callback`. Google accepts only https with a domain name, or `http://localhost`.
4. Enter the client ID and secret, open the library at that same address and choose **Connect Google account**.

If Google ends the connection (access taken back, password changed, six months unused), sending goes off and the mail settings say so until an admin connects again. **Disconnect** also takes the permission back at Google. To remove the client secret, switch mail off, clear the client ID and save.

**For users**: under **Settings → Send to Kindle or another e-reader**, enter the e-reader's mail address. Amazon drops mail from unknown senders, so add the address shown there (the sender address, or the connected Google account) to the *Approved Personal Document Email List* under [Manage Your Content and Devices](https://www.amazon.com/mycd) → Preferences → Personal Document Settings.

- EPUB, PDF, TXT, RTF and HTML are sent as they are; FB2, DOCX and ODT as EPUB. Formats Amazon doesn't take and the library can't convert are not offered.
- Amazon takes up to 50 MB per mail, many mail servers less; a personal Gmail account sends books up to about 18 MB. Set the limit in the mail settings.
- "Sent" means the mail server took the mail. Whether it arrives is up to Amazon.
- Up to 20 books per user and hour. Books waiting during a restart are not sent.

### Corrected metadata and covers

Corrections made with **Edit** on a book page are stored in the PostgreSQL database, and uploaded covers in `custom-covers` inside `Nopds__DataDir`; neither can be recreated from the book files, so back up both. They belong to the book's place in its library (folder, file name, name inside an archive): a book that is moved or renamed starts again with the file's values, and deleting a library deletes its corrections. External converters that read a format other than EPUB directly get the original file, without the corrections.

### Single sign-on with Authentik

1. In Authentik, create an **OAuth2/OpenID Provider** (confidential client, scopes `openid`, `profile`, `email`) with the redirect URI `https://<your-nopds-host>/signin-oidc`, and an **Application** using it (slug e.g. `nopds`).
2. Configure NOPDS:
   ```yaml
   Nopds__Oidc__Authority: "https://auth.example.com/application/o/nopds/"
   Nopds__Oidc__ClientId: "<client id>"
   Nopds__Oidc__ClientSecret: "<client secret>"
   ```
3. The login page gets a **Sign in with Authentik** button. The first sign-in creates a local account (named after `preferred_username`; a number is appended if a local user already has that name — existing accounts are never taken over). By default the account waits until an admin approves it in **Administration → Users**, where admins also grant or revoke admin rights; turn this off in **Administration → Settings → Single sign-on**.

NOPDS must be served over HTTPS for the sign-in round trip (the OIDC correlation cookies are `Secure`). E-readers cannot use SSO: SSO users open their personal feed link from **Settings**, or set a local password there for HTTP Basic auth.

## Development

Requirements: .NET 10 SDK, Node.js 22, Docker.

```bash
docker compose -f docker-compose.dev.yml up -d        # PostgreSQL on localhost:5432
dotnet tool restore                                    # dotnet-ef
dotnet run --project src/Nopds.Web                     # API on http://localhost:5249 (admin / admin123 in Development)
cd src/Nopds.Web/ClientApp && npm install && npm run dev   # SPA on http://localhost:5173 (proxies to the API)
```

Useful commands:

```bash
dotnet test                                            # unit + integration tests (Testcontainers PostgreSQL)
cd src/Nopds.Web/ClientApp && npm run lint && npm run lint:i18n && npm run build
dotnet ef migrations add <Name> -p src/Nopds.Infrastructure -s src/Nopds.Infrastructure -o Data/Migrations
dotnet publish src/Nopds.Web -c Release                # also builds the SPA into wwwroot
```

### Project structure

```
src/Nopds.Domain          Entities and text helpers (language codes, transliteration, normalization)
src/Nopds.Infrastructure  EF Core/PostgreSQL, migrations, Identity user, settings, genre catalog, catalog queries
src/Nopds.Formats         FB2/EPUB/MOBI/CBZ parsers, book storage, covers, hashing
src/Nopds.Scanner         Incremental scanner, INPX reader, scheduler, folder watcher
src/Nopds.Conversion      EPUB 3 converters (FB2, DOCX, ODT, RTF, TXT, HTML), external converters, routing, cache
src/Nopds.Opds            OPDS 1.2 Atom and OPDS 2.0 JSON writers
src/Nopds.Mail            Mail settings, SMTP and Gmail API sending, books to e-readers
src/Nopds.Telegram        Telegram bot
src/Nopds.Web             ASP.NET Core host: API, auth, OPDS/kosync endpoints, SignalR; ClientApp/ = React SPA
tests/Nopds.Tests         Parser, converter and integration tests
docs/                     Notes on the original SimpleOPDS architecture
```

## Acknowledgements

- [SimpleOPDS](https://github.com/mitshel/sopds) by Dmitry Shelepnev — the original project this one is modelled on (catalog structure, OPDS URL scheme, INPX handling, genre list)
- [MailKit](https://github.com/jstedfast/MailKit) — sending mail
- [foliate-js](https://github.com/johnfactotum/foliate-js) — in-browser e-book rendering
- [KOReader](https://github.com/koreader/koreader) — the sync protocol

## License

[GPL-3.0](LICENSE). This project ports logic and data (language codes, transliteration, INPX parsing, the FB2 genre list) from SimpleOPDS, which is licensed under GPLv3.
