# T9 (end-to-end check, image, polish, docs)

Read `docs/orchestration/briefs/common.md` first, then `plan.md`, `notes/series.md` and **all** reports in `reports/`: their "Not checked" and "Open" parts are this task's work list. Worktree `.claude/worktrees/task-09`, branch `task/09-finish`.

## Goal
Version 0.1.6 can be released: everything of T1 to T8 works together, upgrading from 0.1.5 works, the Docker image runs on both platforms, and the docs are complete. No new features.

## Scope
1. **Docker image on GitHub, without publishing.** A new workflow that builds `docker/Dockerfile` for linux/amd64 and linux/arm64 on `task/**`, `improvements` and pull requests. No registry login, no secrets, `push: false`. Then start the image with PostgreSQL and check for both platforms (arm64 emulated, or on an arm64 runner if the repository can use one): health check, sign-in, a scan of a few generated books, **a PDF with metadata and cover, so PDFium and SkiaSharp really load**, a conversion, the web app with its headers. Only on relevant changes, or at most about 10 minutes per run.
   - **Never run `docker.yml`, never push a tag, never push to `main`**: each of them publishes.
   - Do this on GitHub, not on this machine.
2. **Upgrade from 0.1.5**: a database made by the code on `main` (git tag or commit of 0.1.5) with users, reading positions, uploads and settings, then started with this version. All migrations run in one go; statuses, positions, settings, links and rights are right afterwards. Measure the migrations and the first scan on a large generated library (100 000 books or what the machine can take; the author said two minutes for 500 000) and correct the note in the release notes if needed. State plainly in the docs whether going back to 0.1.5 needs the database backup.
3. **One run through everything** in Chrome, as an admin and as a normal user, plus an anonymous reader with public access on: search, edit, shelves, reader with marks, follow, send by mail (fake server), OPDS 1.2 and 2.0, kosync by its protocol. Look for what happens **between** the tasks, for example:
   - an edited title in search, shelves, OPDS, mail attachment and follow notice;
   - a book that disappears and returns: status, shelves, marks, corrections, follows;
   - a user who loses a library, and private uploads: nothing in any list, feed, search suggestion, notice or count;
   - deleting a user removes their marks, shelves, follows and addresses;
   - the Content-Security-Policy on every page, with single sign-on and the Google connection's redirects.
4. **Left open by the reports**: CBZ, DOCX and right-to-left books in the reader; file size alignment on list cards (T5); the "New" label that hides the start of the title on generated covers (T8), fix it; the other three languages on the new pages at 390 px; keyboard use of the new dialogs and menus.
5. **npm advisories**: `npm audit` lists 17, two of them critical. Say for each whether it reaches the shipped app or only the build. Update what can be updated safely, no `--force` without looking. Check NuGet the same way.
6. **Speed**: the main lists, search, home page, book page and OPDS on the large library, compared with 0.1.5. Look at the queries of anything that got clearly slower.
7. **Docs**
   - README: up to date, in the order a new user needs, not longer than necessary; screenshots with generated or public domain books, without personal data, small files. The Docker Hub description is made from it, so keep links and pictures working there (see `docker.yml`).
   - **Backup and restore**: the database, and in the data folder `keys`, `custom-covers` and what else can't be made again; uploads; what is only cache. Commands that you have run yourself, both ways. Without `keys` the mail password and Google connection must be entered again: check that, and whether sign-ins survive.
   - Upgrade notes, and the reverse proxy: the Content-Security-Policy header must not be removed.
   - RELEASE_NOTES 0.1.6: correct, no longer than needed, most important first. Say clearly that this version closes a security hole (scripts in books).
   - `docs/orchestration/pr-description.md`: what changed, how to upgrade, what was and wasn't tested, what the user should try. The orchestrator puts it on the PR.
8. Fix what you find when the fix is small and clear. Report the rest with how bad it is.

No new views, so no mockup. Ask the user only if a real decision comes up.

## Tests
Add tests for what you fix, and for the upgrade if it can be done at a reasonable cost. All tests pass on GitHub, together with the new image check.

## Limits
Check `free -m`, `df -h /` and `uptime` first; one heavy thing at a time. Remove large test data and containers you made. No real mail servers, Telegram or Google. Commit working steps often: the usage limit can stop a session at any time.

## Report
A table of everything from 1 to 6 with checked, how, and result. Then a short list of what only the user can try (real KOReader, Kindle mail, Google, Telegram, phones), most important first, with steps.
