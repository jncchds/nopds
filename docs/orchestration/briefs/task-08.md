# T8 (follow authors and series)

Read `docs/orchestration/briefs/common.md` first, then `notes/series.md` and `reports/task-02.md`, `reports/task-04.md`, `reports/task-05.md`, `reports/task-07.md`. Worktree `.claude/worktrees/task-08`, branch `task/08-follow`.

## Goal
A user follows an author or a series and learns about new books: on the web, through Telegram when their account is linked, and by mail when mail is set up.

## Scope
1. **Follow** button on the author and series pages, and in the bot's author and series lists. A page listing what the user follows, with unfollow. Private to the user, with a sensible limit.
2. **A follow must survive** what scans and edits do to authors and series: rows without books are removed and made again, books are edited (T4), names change. Decide how a follow is anchored, and test: files gone and back, a rescan, an edited author.
3. **What counts as new**: a book added to the catalog after the follow started, that the user can see. These are not new: a moved or renamed file, a changed file, a book that was missing and came back, a re-read of metadata, another copy or format of a book the user already heard about. Decide what an edit that adds a followed author means, and write it down.
4. **When**: after a scan or an upload, in the background, so scans don't get slower. One message per user with all new books, shortened when there are many: a first import of 100 000 books must not send 100 000 messages. Notices survive a restart: none lost, none sent twice.
5. **Access**: check what the user may see when the notice is sent, not only when the book was found. Private uploads never reach anybody else. Blocked users get nothing. Users who lose access to a library stop getting its books.
6. **On the web**: new books from what the user follows, with a count that goes away when seen. Fit it into the existing home page and navigation, no new notification system.
7. **Telegram**: only for linked accounts, in the user's language, with a button to the book's card. Respect Telegram's rate limits, and stop for users who blocked the bot. Works while the bot is off: nothing piles up without bounds, nothing crashes.
8. **Mail**: `Mailer.Available` and `Mailer.SendAsync` from `Nopds.Mail`. As with Send to Kindle, nothing about mail shows while mail isn't configured.
   - **Never to the e-reader address**: that one is for books.
   - Look at what the account's own mail address is today. If nobody has verified it, have the user confirm it with a link or code before notices go there, so the server can't mail strangers. Rate limit that.
   - At most one mail a day per user, plus an unsubscribe link that works without signing in and can do only that. Links use a configured public address, never the Host header; T7 has a public address among the Google settings, so check whether it can serve both without confusing SMTP users.
9. **Settings**: the user chooses Telegram, mail, both or none. Both are off until chosen; the web list always works.
10. Titles and names from books are untrusted: escape them in Telegram HTML and in mail headers and text.
11. **OPDS**: a feed of new books from what the user follows, next to the shelves of T5, not offered to anonymous readers.

## Mockup
New: the follow button, the list of followed authors and series, new books on the home page, and the notice settings. 1280 and 390 px, light and dark. Show the text of a Telegram message and of a mail too. Ask for approval with AskUserQuestion before building the views, and do the backend meanwhile.

## Tests
Integration: every point of 2, 3 and 5; a large import gives one message; restart in the middle; mail not configured; unsubscribe and confirm links (wrong, used, another user's); a failing Telegram or mail server; escaping. Use the fake SMTP server and fake bot from T7. vitest for new logic. All existing tests pass, and the speed of a scan stays the same: measure before and after.

## Runtime check
Chrome with a scratch database and library: follow, add files, scan, see the new books, get the mail in the fake server, unsubscribe, switch mail off. **Never contact real mail servers or Telegram.** Send screenshots of the real views.

Check `free -m`, `df -h /` and `uptime` first. Commit working steps often: the usage limit can stop a session at any time.

## Docs
README feature lines, release notes.
