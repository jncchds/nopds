# T9 report: end-to-end check, image, polish, docs

Branch `task/09-finish`, on top of `improvements`. No migration, no new package. Version 0.1.6 can be released.

Commits: image check; npm updates and a flaky PDF test; empty-folder guard, label on covers, tests across features; page loads and the sign-in limit; cut-off page loads; keyboard; docs.

## Checked

| What | How | Result |
|---|---|---|
| Image, amd64 and arm64 | Workflow "Image check" (`image.yml`, `docker/check/`), native runners, publishes nothing | Pass on both, about 4 minutes: start, PDF covers, conversion, headers, compressed files |
| Update from 0.1.5 | Same workflow: published 0.1.5 image with users, positions, uploads, settings, feed link, kosync, then this one | Pass; the web session survives too |
| Backup and restore | Same workflow, commands of the README | Pass |
| Start without `keys` and `jwt.key` | Same workflow | Mail goes off and asks for the password again; sign-ins stay |
| Going back to 0.1.5 | 0.1.5 started on the updated database | Runs, but search never finds the books it adds. README: restore the backup |
| Large library, 101,000 books | Generated: 100,000 FB2 in 100 ZIPs, 1000 PDFs, database limited to 700 MB | Migrations 24 s (the note's "two minutes for 500,000" fits), first scan 3.2 s, next 1.0 s |
| Speed against 0.1.5 | Medians over the same data | Books 1351 → 281 ms, broad search 254 → 37, alphabet 682 → 172, OPDS books 597 → 191. A little slower: word search 18 → 42, book 15 → 35, series 13 → 46, genres 198 → 257, all books 91 → 121 |
| Between the features | `TogetherTests` (new) | Corrected title in lists, search, OPDS, notices, mailed file; hidden book returns with everything; lost library; upload made private; deleted user |
| All pages, 4 languages, 390 px | Chrome, script | Nothing wider than the page, no console or CSP errors |
| CSP with SSO and Google | Chrome, fake OIDC server, Google answer intercepted | Redirects work; new account waits for approval, second sign-in works |
| Reader: CBZ, DOCX, right-to-left EPUB, PDF, MOBI | Chrome | Open, turn, save and reopen at the place; the left arrow goes on in the right-to-left book |
| Book with scripts and a remote picture | Chrome | Nothing ran, nothing loaded |
| Highlights, marks list, appearance | Chrome | Work |
| Normal user | Chrome and API | Follow shows the new book; another user's private upload is not found; book sent to the fake mail server |
| Visitor without account, public access | Chrome and API | Browses and reads; ten personal or admin endpoints answer 401; no private uploads in lists or OPDS 2.0 |
| kosync | HTTP and Chrome | Place set by the protocol opens on the web; the web's place comes back |
| File size on list cards (T5) | Measured in Chrome | Flush right |
| "New" on generated covers (T8) | Chrome | Was over the title; fixed |
| Keyboard | Chrome | Status control fine; shelf dialog and download menu fixed |
| npm advisories, 17 | `npm audit`, `npm audit fix` without `--force` | 13 gone, 4 moderate left, see below |
| NuGet | `dotnet list package --vulnerable` | None |

**npm**: only `react-router` and `ws` belong to the shipped app, and the advisories concern server rendering and Node, which the app does not use; both are updated. All others are build or test tools, including the two critical ones (`vite`, `cross-spawn`), updated. Left are `glob`, `minimatch`, `workbox-build` and `vite-plugin-pwa`: build only, they see nothing but the project's own patterns, and the offered fix is a downgrade.

## Fixed

- **Empty library folder**: a scan removed all books with everybody's reading data when the drive was not mounted. It now fails and changes nothing.
- **Signed out by many page loads**: refreshing the session counted as a sign-in attempt (20 a minute). It has its own limit of 300.
- **Signed out everywhere by a cut-off page load**: a page closed or reloaded while it refreshes never got its new cookie, and the old one counted as stolen. A replaced token now works for 30 more seconds, continuing from the newest one. Afterwards, reuse still ends all sessions.
- "New", "private" and "×N" over the title on generated covers.
- Shelf, user and library dialogs start in their first field and give the focus back; arrow keys and Esc in the download menu.
- `PdfTests` depended on the scan order.

## Docs

README in the order a new user needs, about as long as before with the new sections in it, with three pictures (generated and public domain books), settings in `.env`, updating, backup and restore, reverse proxy. The old quick start gave the book folder on the command line only, so the next `docker compose up` mounted an empty one. Release notes reordered, the security fix first. `pr-description.md` is new.

## Open, worst first

1. **Partly missing files** still remove their books and all reading data in them, as in 0.1.5, unless soft delete is on. The README recommends it. *Decision for the user*: soft delete on by default for new libraries? I would do it.
2. Moved or renamed files count as removed and new; statuses, marks and corrections don't follow.
3. Changed libraries or admin rights reach the web app within 15 minutes (OPDS at once), as in 0.1.5; documented.
4. The web app treats a failed session refresh as signed out, also when only the network failed.
5. Publishing twice into the same working copy can fail on a stale list of web files; publish again with `-p:SkipSpaBuild=true`. Clean builds, as in Docker, are not affected.
6. GitHub warns that some actions still name Node 20. The log shows a harmless `libgssapi_krb5` line, as in 0.1.5.

## Not checked

The bot's buttons in a running Telegram (tests use a fake Bot API). Real KOReader, Kindle, Google and Authentik. Safari, Firefox, real phones, screen readers. The restored backup was checked on a new installation, not over an existing one.

## Only the user can try

The list with steps is in `pr-description.md`: update a copy of the real library, KOReader, Kindle, Telegram, Google, phone.
