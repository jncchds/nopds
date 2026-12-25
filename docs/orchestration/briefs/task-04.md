# T4 (metadata editing)

Read `docs/orchestration/briefs/common.md` first, then `reports/task-02.md` and `reports/task-03.md`. Worktree `.claude/worktrees/task-04`, branch `task/04-metadata`.

## Goal
Wrong or missing metadata can be corrected in the web app, and the correction survives every rescan. Book files are never modified.

## Scope
1. **Storage.** A new table for edits, keyed like `Upload` (library, path, entry name), so an edit outlives a removed and re-added book row. Each field is separately "edited" or not: title, authors (ordered), series with number, genres, language, date, annotation, cover. An edited-to-empty field differs from an untouched one.
2. **Applying.** One place merges edits over what was read from the file, used by `ScanWriter` and by saving an edit. Everything derived follows: `SearchTitle`, `SearchText` (`SearchWords.TextOf`), `LangCode`, `DupGroupKey`, author, series and genre rows, `StatsInvalidation`. It must also work for INPX books, for T3's one-time re-read, and when a scan runs at the same moment as an edit: neither may lose the other's work.
3. **Who.** Admins edit any book, uploaders edit their own uploads, nobody else; check in the endpoint, and tell the client per book whether it may edit. A private upload's names must not become visible to others through suggestions.
4. **API.** Read the current values together with the file's own values and which fields are edited; save; reset one field or all to the file's values. Validate lengths and counts. Refuse a save that is based on a version someone else has changed since.
5. **Cover.** Upload an image (JPEG, PNG, WebP; bounded bytes and pixels, decoded and re-encoded on the server), remove it, or go back to the book's own. Keep it in the data directory, not the cache, since clearing the cache must not lose it. Browsers cache covers for a week: change the URL when the cover changes, in the web app and in OPDS.
6. **Conversions** use catalog metadata, so converted downloads carry the edits; make sure cached conversions made before an edit aren't served after it. The original download stays byte for byte the same (KOReader matching depends on it).
7. **Web.** An Edit button on the book page opens the form: authors and series with suggestions from the catalog, genres from the genre list in the user's language, a mark on edited fields with "back to the file's value", cover upload with preview. Unsaved changes ask before leaving.
8. Unused authors and series left after an edit are handled like the existing maintenance cleanup does.

Out of scope: bulk editing, fetching metadata from the internet, writing into files.

## Mockup
The edit form is new: send a mockup early (1280 and 390 px, light and dark) and wait for the user's approval before building it. Do the backend meanwhile.

## Tests
Integration: an edit survives a rescan, a changed file, a delete and restore, and a full removal and re-add; reset; permissions (admin, uploader, other user, anonymous); search, authors, duplicates and OPDS show the edit; edit during a scan; concurrent edits; cover replace and reset; converted output has the edited title. All existing tests pass.

## Runtime check
Edit a book in headless Chrome, rescan, look at the book page, search and OPDS. Send screenshots of the real form.

Check `df -h /` first; disk is tight.

## Docs
README feature line, a sentence on where edits and covers are stored (T9 writes the backup section and needs it), release notes.
