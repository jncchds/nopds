# T6 (reader comfort)

Read `docs/orchestration/briefs/common.md` first, then `reports/task-01.md`, `reports/task-03.md` and `reports/task-05.md`. Worktree `.claude/worktrees/task-06`, branch `task/06-reader`.

## Goal
The web reader is pleasant for whole books: it can be set to the reader's taste, remembers places and passages, and finds text.

## Scope
1. **Appearance** for reflowable books, in one panel, applied at once and remembered on the device like the font size is today:
   - font: the book's own, a serif, a sans (Literata and Inter are already bundled and must work inside the book's iframe, offline too), size, line spacing, margins and maximum line width, justified or not;
   - theme: like the app, light, sepia, dark;
   - pages or continuous scrolling (foliate's paginator supports both). The position, keys, progress saving and T1's rules must work in both.
   - PDFs: only what makes sense there (theme, zoom). Don't show controls that do nothing.
2. **Bookmarks** (all formats, PDF too): add and remove at the current place, list with chapter, percentage and date, jump.
3. **Highlights with notes** (reflowable books): select text, choose one of a few colours, add a note, edit, delete; shown when the book is opened again; listed together with the bookmarks. Must work with touch selection. For PDFs highlights are out of scope: say so in the report, and don't offer them.
4. **Storage** on the server, private to the user, so marks follow them between devices. Anchor by position plus the quoted text and a little context, so a mark can be found again when a converted book was generated anew; a mark that can't be placed stays in the list. Bound the count per book and all lengths. Access: only for books the user can see; marks come back when access does. They survive what reading positions survive. Clearing the history doesn't delete them.
5. **Export** a book's highlights and notes as Markdown from the list. Escape what needs escaping.
6. **Search in the book**: reflowable books through foliate's search, PDFs through pdf.js. Results with context and chapter as they are found, jump, next and previous, cancel. Must not freeze the page on a large book.
7. **Text in notes and books is untrusted**: render notes as text, and check that nothing in a book can run script or reach the app's page or token.
8. **Slow MOBI**: one 927 KB section took 11 to 40 s to open in the middle (T1). Measure where the time goes. If a contained fix exists on our side, do it; otherwise show that the book is still loading and write down the cause. Don't fork the library for this.
9. Keyboard: shortcuts for the new functions without breaking those from T1 and T3, and none while typing in a field. Focus goes somewhere sensible when panels open and close, Escape closes them.

## Mockup
New: the appearance panel, the panel with contents, marks and search, and the selection menu. The header has little room on a phone, so show how it all fits at 390 px. Send a mockup early (1280 and 390 px, light, dark and sepia) and wait for the user's approval before building the views. Ask with AskUserQuestion, so the answer is easy to give. Do the backend meanwhile.

## Tests
Integration: marks (create, edit, delete, limits, other users, lost access, rescans, history cleared). vitest: settings, anchoring by text, export, shortcuts. All existing tests pass.

## Runtime check
In a current headless Chrome: every setting in both modes, highlight, reload, note, search, export; EPUB, FB2, a converted DOCX or TXT, and a PDF; positions still right after changing font, margins and mode, and nothing saved to the server by such a change alone. Send screenshots of the real views.

Check `df -h /` and the load (`uptime`) first: other projects' tests sometimes saturate this disk, and timeouts then prove nothing.

## Docs
README feature lines, release notes.
