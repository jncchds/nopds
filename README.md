# .NET OPDS by CHDS

A self-hosted e-book library server: scan your book folders, browse and read them in a modern web app, and serve them to e-readers over **OPDS**.

Built with **ASP.NET Core (.NET 10)**, **PostgreSQL** and a **React + TypeScript** single-page app, served together from one process.

> Inspired by [SimpleOPDS (sopds)](https://github.com/mitshel/sopds) by Dmitry Shelepnev. The OPDS URL layout is kept compatible, so existing reader bookmarks keep working.

![Home page](docs/images/home.png)

## What it does

- **Library**: several folders with their own schedule; FB2, EPUB, MOBI/AZW3, PDF, DJVU, CBZ, TXT, RTF, DOC/DOCX, ODT and HTML, also inside ZIP archives and **INPX** collections. Only new and changed files are read again. Editions of the same book are shown as one.
- **Finding books**: by title, author, series, genre, folder and alphabet; search takes words in any order and forgives typos.
- **Reading in the browser**: with saved position, fonts and themes, bookmarks, highlights with notes, and search in the book. Everything above except DJVU and DOC opens.
- **E-readers**: **OPDS 1.2 and 2.0** catalogs, progress sync with **KOReader** both ways, **Send to Kindle** by mail, and conversion to EPUB on download (to other formats with external tools such as `ebook-convert`).
- **Yours alone**: read status, shelves, history, and following authors and series, with notices by Telegram or mail.
- **Corrections**: fix title, authors, series, genres, annotation or cover in the web app; the files stay as they are.
- **Users**: per-library access, uploads (public or private), optional public access without an account, single sign-on with Authentik or another OpenID Connect provider.
- **Telegram bot** (optional): search, download, upload, follow.
- In **Ukrainian, English, Polish and German**, light and dark, installable as an app, with recently opened books offline.

![Reader with highlights](docs/images/reader.png)

![On a phone: a book, search with a typo, reader appearance](docs/images/phone.png)

## Quick start (Docker)

```bash
git clone https://github.com/jncchds/nopds.git
cd nopds
```

Make a file `.env` there:

```
NOPDS_BOOKS=/path/to/your/books
NOPDS_ADMIN_PASSWORD=choose-a-password
```

and start it with `docker compose up -d --build`. Open <http://localhost:8080>, sign in as `admin`, go to **Administration → Libraries → Add library**, choose `/books` (the folder from `NOPDS_BOOKS`) and start a scan. Mount more folders in `docker-compose.yml` to add more libraries.

Keep the settings in `.env`, not on the command line: a later `docker compose up` without them would mount an empty folder.

To use the published image instead of building, set `image: jncchds/nopds:latest` in `docker-compose.yml` and remove its `build` part.

**Drives that come and go**: when a library's folder is empty, a scan changes nothing. But when only some files are gone, their books are removed together with everybody's statuses, positions and highlights in them. Turn on **Keep removed books (soft delete)** in the library's options to hide them until the files return.

## Connecting readers

| Client                     | URL                                                          |
|----------------------------|--------------------------------------------------------------|
| OPDS 1.2 with login        | `http://<host>:8080/opds/`                                   |
| OPDS 1.2 personal link     | `http://<host>:8080/opds/t/<token>/` (see **Settings**, also as QR code) |
| OPDS 2.0                   | `http://<host>:8080/opds/v2/` or `…/opds/t/<token>/v2/`      |
| One library only           | add `l/<libraryId>/`, e.g. `/opds/l/2/`                      |
| KOReader progress sync     | Custom sync server `http://<host>:8080/kosync`, your user name and the sync password set in **Settings** |

Any OPDS 1.2 client should work (KOReader, Moon+ Reader, FBReader, Librera, …); OPDS 2.0 is supported by newer apps such as Thorium and Readest.

## Updating

Make a [backup](#backup-and-restore), then:

```bash
git pull && docker compose up -d --build                  # built here
docker compose pull nopds && docker compose up -d         # published image
```

The database is updated on the first start. What changes is in the [release notes](RELEASE_NOTES.md).

**Going back**: the database is not changed back. To return to an older version, restore the backup made before the update. 0.1.5 does start on a 0.1.6 database, but search won't find the books it adds, not even after updating again.

## Backup and restore

| What | Where | Without it |
|---|---|---|
| Database | volume `nopds-db` | Users, positions, statuses, shelves, highlights, corrections and settings are lost |
| `keys` | data folder (`nopds-data`) | The mail password and Google connection must be entered again |
| `custom-covers` | data folder | Covers you uploaded are lost |
| `jwt.key` | data folder | Nothing; made again, sign-ins stay |
| `cache`, `logs` | data folder | Nothing; made again |
| Uploaded books | the folder mounted at `/uploads` | The books are lost |

The books in your libraries are only read, so they are not part of this. Copy the upload folder with your usual tools; for the rest:

```bash
docker compose stop nopds
docker compose exec -T postgres pg_dump -U nopds -Fc nopds > nopds.dump
docker compose run --rm -T --no-deps --entrypoint tar nopds -C /data --exclude=./cache --exclude=./logs -czf - . > nopds-data.tgz
docker compose up -d
```

`nopds-data.tgz` holds keys and `nopds.dump` personal data: keep both private.

To restore, on this or a new server (**this replaces the database**; some people will have to sign in again):

```bash
docker compose stop nopds
docker compose up -d --wait postgres
docker compose exec -T postgres dropdb -U nopds --if-exists --force nopds
docker compose exec -T postgres createdb -U nopds nopds
docker compose exec -T postgres pg_restore -U nopds -d nopds < nopds.dump
docker compose run --rm -T --no-deps --entrypoint tar nopds -C /data -xzf - < nopds-data.tgz
docker compose up -d
```

## Using it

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

Changes to a user's libraries or admin rights reach the web app within 15 minutes, OPDS at once.

### Reverse proxy

- Forward `X-Forwarded-Proto` and `X-Forwarded-Host`, so OPDS links use the public address, and `X-Forwarded-For`, so the limit on sign-in attempts counts each visitor and not the proxy. Don't let clients reach the app around the proxy: these headers are trusted.
- Allow WebSockets for `/hubs/` (scan progress).
- **Don't remove or replace the `Content-Security-Policy` header.** It keeps scripts inside books from running with the reader's account.
- Allow request bodies as large as `Nopds__UploadMaxMegabytes` if users upload.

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

Set up mail in **Administration → Settings → Mail**. Until it is complete and switched on, users see nothing about it; no restart is needed either way. **Send test** tries what is entered and shows the server's answer. Passwords, client secrets and Google connections are stored encrypted with the keys in `keys` inside `Nopds__DataDir` and are never shown again.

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

Corrections made with **Edit** on a book page are stored in the PostgreSQL database, and uploaded covers in `custom-covers` inside `Nopds__DataDir`. They belong to the book's place in its library (folder, file name, name inside an archive): a book that is moved or renamed starts again with the file's values, and deleting a library deletes its corrections. External converters that read a format other than EPUB directly get the original file, without the corrections.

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
