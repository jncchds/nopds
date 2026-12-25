# T8 report: following authors and series

Branch `task/08-follow`, on top of `improvements`. One migration: `Follows`. No new package or project. Mockup approved by the
user: `docs/orchestration/mockups/follow/`.

Commits: mockup; server part; tests; web part; web fix after the runtime check; this report with README and release notes.

## Built

- **Follows** keep the name, not only the id, so they survive authors and series that are removed and made again. Up to 500 each.
- **`FollowService`** looks for new books in the background after scans, uploads and edits (`FollowWorker`, 30 s after the last
  change, never during a scan) and stores them per user. A follow remembers the books it has heard of by content.
- **`NoticeSender`** claims waiting books, checks access again and sends one message per user and channel. Telegram at most
  every 15 minutes, mail every 24 hours, retries from 15 minutes doubling to 24 hours.
- **Web**: Follow button, page **Following** (new books, list of follows), count in the menu, section on the home page, "New"
  on covers, section in the settings, page for the link that stops mails, address of the library in the SMTP settings.
- **Telegram**: follow buttons in author and series lists, notice with a button to each book, off for users who blocked the bot.
- **OPDS**: `shelves/following` in 1.2 and 2.0, for users who follow something.
- **Endpoints** (under `/api/v1`): `GET/POST /follows`, `DELETE /follows/{id}`, `GET /follows/unseen`, `POST /follows/seen`,
  `GET /books?news=true`, `GET/PUT /me/notices`, `POST/DELETE /me/notices/address`, `POST /me/notices/address/confirm`,
  `POST /unsubscribe/{token}` (anonymous).

## Decisions

- **An edit that adds a followed author** is news only if the book came in after the follow and in the last 7 days. The same for
  hidden books that become visible. Changes that come from the file are never news.
- **A name replaced by an edit**, one for one and with no books left under the old one: followers who can see the book also
  follow the new name and keep the old one.
- Admins are not told about private uploads of others. An own private upload is news for its owner.
- **Never twice, rarely lost**: a message is claimed before it is sent. Refusals and timeouts are sent again; if the app dies
  during the sending itself, that one message is not repeated. The web list has the books anyway.
- A channel switched on later tells only of later books. Waiting notices end after 30 days, the web list goes back 90 days.
- The first mail comes right after the books are found, the next one at least 24 hours later.
- The public address (`PublicUrl`) is now also a field of the SMTP settings and may be http there; Google keeps its strict
  rule. Without it, no mails about new books are offered. The Host header is never used.

## Tests

- Server: 33 cases in `FollowTests`: every point of the brief's 2, 3 and 5, large import, restart in the middle, failing
  Telegram and mail servers, confirming, unsubscribing, limits, escaping.
- Web: vitest for the logic (82 in all), type check, lint, `lint:i18n` in 4 languages.
- The whole suite runs on GitHub for this branch.
- **Scan speed**, 4000 books, old and new version in turns: import 8.0 / 4.6 / 5.7 s before, 7.2 / 4.2 / 5.5 s after (with 40
  followed authors from the second round on); unchanged files 0.06-0.08 s before, 0.05-0.11 s after.

## Checked at runtime (Chrome, scratch PostgreSQL, fake SMTP server)

- Follow, add files, scan: count after 5 s; list, home page and count going away; a followed author whose last book is gone.
- Address confirmed with the code (a wrong one refused), one mail for two books, its link opened in a browser without
  sign-in, mail off afterwards; an unknown link; mail switched off by the admin: nothing says "mail" any more.
- 1280 and 390 px, light and dark, in English: nothing wider than the page.
- Found there and fixed: the list of follows offered mail while mail was off.

## Not checked

- **Real Telegram and real mail servers**, as the brief asks. Everything of the bot is tested only against a fake Bot API.
- The other three languages in the browser (only their keys), Safari, Firefox, real phones, screen readers.
- Retries over days and the 24 hours between mails run with shortened times in the tests.

## Open points

- On generated covers the "New" label hides the start of the title drawn on the cover; the title is also below it.
- Names of two-word surnames are turned around as everywhere in the app ("Le Guin Ursula" becomes "Guin Ursula Le").
