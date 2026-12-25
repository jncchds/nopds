# T1 (reading fixes)

Read `docs/orchestration/briefs/common.md` first. Worktree `.claude/worktrees/task-01`, branch `task/01-reading-fixes`.

## Goal
Reading progress is never lost and moves both ways between the web reader and KOReader. The series gets a CI workflow that tests branches.

## Scope
1. **CI first.** Add `.github/workflows/tests.yml`: on pushes to `task/**` and `improvements`, and on pull requests to `main`. Jobs: `dotnet test` (as in `docker.yml`), and the web app (`npm ci`, `lint`, `lint:i18n`, `test`, `build`). No secrets, `permissions: contents: read`, timeouts, and cancel superseded runs. It must never publish. Leave `docker.yml` as it is.
2. **Reproduce** findings 1 to 4 and 6 in `plan.md` before fixing them, and say in the report which were real.
3. **Open at the right place.** With no usable location, or when KOReader's progress is newer than the web location, go to the newer position (foliate's `goToFraction` at least). Opening a book must not save anything until the reader has really moved from the restored position. A stale tab must not silently overwrite newer progress; choose a simple rule and document it.
4. **Web to KOReader.** KOReader jumps using the `progress` string, not the percentage: check its source (`plugins/kosync.koplugin`) for what each document type expects (XPointer for reflowable, page number for paged). For natively opened EPUBs, convert between the reader's position and a KOReader XPointer in both directions, with unit tests, and fall back to the percentage when that isn't possible. Never send KOReader a string it can't use: if you can't make a valid one, don't publish the web position for that book. Converted books have another file hash, so don't sync those. State the limits in the report.
5. **Flush on close.** Pending progress is saved when the reader unmounts, the tab is hidden or the page closes (`keepalive` fetch with the auth header).
6. **Keys inside the book iframe** work (foliate's `load` event gives the document), without breaking text selection or typing in fields.
7. **Access checks**: the kosync mirror and `/progress` only touch books the user may see. If several visible books share a hash, handle that deliberately.
8. `VERSION` to 0.1.6 and the release notes section.

## Tests
Integration tests for kosync to web, web to kosync, newest wins and invisible books; vitest for the position logic, flush and no save on open. All existing tests pass.

## Runtime check
Run the app with a few books from `tests/Nopds.Tests/TestData`, drive the reader in headless Chrome, and simulate KOReader with curl: 40 % from KOReader opens at about 40 % on the web and stays; a web page turn followed by an immediate close is kept and shows up in the kosync answer; arrow keys work after clicking in the text. A real KOReader isn't available: say so in the report.

## Docs
README's KOReader part if behaviour changes. No new views, so no mockups.
