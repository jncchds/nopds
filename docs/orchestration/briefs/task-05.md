# T5 (shelves and read status)

Read `docs/orchestration/briefs/common.md` first, then `reports/task-01.md`, `reports/task-02.md` and `reports/task-04.md`. Worktree `.claude/worktrees/task-05`, branch `task/05-shelves`.

## Goal
People can plan and organise their reading: each book has a status (want to read, reading, finished, or none), and users make their own named shelves. Today there is one automatic list per user, "Bookshelf", holding whatever was opened or downloaded.

## Scope
1. **Status**, per user and book, set by hand on the book page and in list cards:
   - "Want to read" works for books never opened.
   - Reading in the web reader or KOReader moves want to read or none to reading, and the end of the book to finished. Downloading alone doesn't change the status.
   - A status set by hand isn't undone by a late or repeated sync of an old position; reading on after that counts as reading again. Write the rules down and test them.
   - Existing data: `Finished` becomes finished, a real position becomes reading, only opened or downloaded stays without a status.
   - All position changes keep going through T1's `ReadingProgress`; "continue reading" on the home page shows books being read.
2. **Named shelves**: private to their user. Create, rename, delete (the books stay in the library), order, add and remove books, a book on any number of shelves. Bound the number of shelves, books per shelf and name length. Names are unique per user, ignoring case.
3. **The existing Bookshelf** stays as the history of opened and downloaded books, at the same URLs in the web app and in OPDS (`shelf`, search type `u`).
4. **Visibility.** Shelves and statuses never show a book the user can't see any more; it comes back when access does. Ids of other users' shelves answer 404.
5. **Rescans.** Shelf entries and statuses survive what reading positions survive. When duplicates are hidden, the edition put on a shelf is the one shown there.
6. **Web.** A shelves page with the statuses and the user's shelves, each opening as a book list with the usual cards, sorting and filters where they fit; a control on the book page and on cards to set the status and choose shelves, creating one in place; status visible on cards without crowding them. Bulk: from a shelf, remove several books at once.
7. **OPDS** (1.2 and 2.0): under the user's shelf entry, or next to it, feeds for each status and each named shelf, paged like other feeds. Existing URLs keep working. Works with login and with the personal feed link; nothing for anonymous callers.
8. **Telegram bot**: a button on the book card to put a book on "want to read" and take it off. Nothing more.

## Mockup
New: the shelves page and the status and shelf control. Send a mockup early (1280 and 390 px, light and dark) and wait for the user's approval before building the views. Do the backend meanwhile.

## Tests
Integration: the status rules, including web and KOReader reading; migration of existing states; shelves (limits, names, order, other users); visibility lost and regained; rescans; OPDS feeds for both versions and both ways to sign in. vitest for new client logic. All existing tests pass.

## Runtime check
In headless Chrome: set statuses, make shelves, read to the end and see the status change, open the feeds with curl. Send screenshots of the real views.

Check `df -h /` first; disk is tight.

## Docs
README feature lines, release notes.
