# NOPDS 0.1.6

**Closes a security hole**: until now a book could run scripts in the web reader and act with the account of whoever opened it.

## What changed

- **Reading**: PDFs in the browser, bookmarks, highlights with notes, search in the book, fonts and themes, progress both ways with KOReader.
- **Finding and keeping**: search in any word order that forgives typos, filters, read status, private shelves, following authors and series with notices, corrected titles and covers.
- **Mail**: books to a Kindle or another e-reader, through SMTP or Google.
- **Safer**: scripts in books are blocked, an empty library folder (drive not mounted) no longer removes the books, opening many pages quickly no longer signs people out, packages with known security problems are updated.

The full list is in `RELEASE_NOTES.md`.

## How to upgrade

1. Make a backup (README, "Backup and restore"). Going back to 0.1.5 needs it.
2. Update as usual. The first start changes the database: about 25 seconds for 100,000 books, two minutes for 500,000.
3. Behind a reverse proxy, leave the `Content-Security-Policy` header alone.

Merging to `main` publishes the image and the Docker Hub text. The pictures in that text work only once this is on `main`.

## Tested

- All automated tests, on GitHub.
- The Docker image on amd64 and arm64: start, update from the published 0.1.5 with its data, features, backup and restore, start without the keys (workflow "Image check", publishes nothing).
- A library of 101,000 books: update, scans, and speed against 0.1.5. Lists and broad searches are 3 to 7 times faster; some pages take 10 to 30 ms longer.
- In Chrome, on desktop and phone size, in all four languages: every page; the reader with EPUB, PDF, CBZ, DOCX, MOBI and a right-to-left book; a book with scripts (none ran); single sign-on, mail and following against fake servers; visitors without an account.

## Not tested

Real KOReader devices, Kindle delivery, Google, Telegram, Authentik, real phones, Safari, Firefox and screen readers.

## Please try, most important first

1. **Update a copy of your real library**: back up, update, sign in, check that positions and history are there.
2. **KOReader**: set the sync server and document matching "Binary", read an EPUB downloaded from the library, open it on the web, turn some pages, then sync in KOReader.
3. **Kindle**: set up mail, press **Send test**, enter your Kindle address, approve the sender at Amazon, send an FB2 and an EPUB.
4. **Telegram bot**: search, press "want to read", follow an author, add a book by that author, wait for the notice.
5. **Google account for mail**, if you want it: follow the README, connect, send, disconnect.
6. **Phone**: open a book, select text and highlight it, install the app, open a recent book offline.
