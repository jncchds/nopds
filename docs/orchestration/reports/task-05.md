# T5 report: shelves and read status

Branch `task/05-shelves`, based on `improvements`:
- storage, status rules, API, OPDS feeds, Telegram button, migration, tests
- mockup, approved by the user as it was
- the pages, status control and card changes, vitest
- README, release notes, this report

## What was built
- **Statuses**: table `book_statuses` (user, book, status, chosen by hand or not, when). It is separate from the history in `reading_states`, so a never-opened book can be planned and clearing the history doesn't lose plans.
- **Rules**: `ReadingStatusRules` holds them in one pure function, called only from `ReadingProgress`. In short: the first position, or one further than the last, is "reading"; the end is "finished"; opening and downloading change nothing. A status chosen by hand stays when an old position is repeated. KOReader's first new position after the choice may be older than it, so it only shows where the device is; the next one counts. The web reader sends how long ago the page was turned, so a late save doesn't undo a choice either.
- **Shelves**: tables `shelves` and `shelf_books`; up to 100 per user, 5000 books each, names up to 100 characters and unique per user ignoring case. One lock per user covers positions, statuses and shelves.
- **Migration** `ShelvesAndStatuses`: finished positions become "finished", real positions "reading", books only opened or downloaded get no status.
- **Lists**: statuses, shelves and the history are never de-duplicated, so the edition the user chose is the one shown.
- **Web**: `/shelves` (statuses, history, shelves), `/shelves/want|reading|finished`, `/shelves/{id}` with sorting, language and format filters, and bulk removal. The status control is on the book page, list cards and cover tiles, and makes a shelf in place. The history stays at `/shelf`. "Continue reading" on the home page and in the sidebar lists books with the status "reading".
- **Telegram**: a button on the book card puts on or takes off "want to read".

## Endpoints
| Endpoint | Purpose |
|---|---|
| `PUT /api/v1/books/{id}/status` | set the status |
| `GET /api/v1/shelves?book=&covers=` | statuses, history and shelves; which hold the book |
| `POST /api/v1/shelves`, `GET`, `PUT`, `DELETE /api/v1/shelves/{id}` | create (optionally with a book), read, rename, delete |
| `PUT /api/v1/shelves/order` | order |
| `PUT`, `DELETE /api/v1/shelves/{id}/books/{bookId}` | add, remove |
| `POST /api/v1/shelves/{id}/books/remove` | remove several |
| `GET /api/v1/books?status=&onShelf=` | the books |
| `/opds/shelves/`, `/opds/v2/shelves/` | feeds: `want`, `reading`, `finished`, `{id}`; also under `/opds/t/{token}` |

Books carry `reading` (status and progress). `PUT /api/v1/progress/{id}` accepts `age`. `/api/v1/shelf?unfinished=true` now means the status "reading". Other people's shelves are 404 everywhere; anonymous callers get 401 from the API and 404 from the feeds of a public catalog.

## Tests
The Tests workflow is green on GitHub: .NET 184 of 184, web job passed. New: `ShelvesTests` (10, covering the brief's list: web and KOReader, migration, limits, names, order, other users, access lost and regained, rescans, feeds with both sign-in ways, paging), `ReadingStatusRulesTests`, `cachedBooks.test.ts` and a `progressSaver` case. 47 vitest cases in all.

## Verified at runtime
Debug build with the production web build, scratch PostgreSQL, headless Chrome, ten generated FB2 files: planning with one click, a shelf made in place by keyboard, a taken name refused, reading to the end and paging back, a status set on a tile and shown without a reload, bulk removal, order, renaming; no sideways scrolling at 1280 and 390 px in both themes. OPDS 1.2 and 2.0 feeds with curl and Basic sign-in.

This run found a crash that the tests had missed: opening the status menu broke the page in current Chrome, because `scrollIntoView` returns a promise there and React took it for a cleanup. Fixed and checked.

## Not verified
- The Telegram button: compiled, and the service behind it is tested, but the bot was not run.
- The right alignment of the file size on list cards on wide screens was corrected after the screenshots and not looked at again.
- A second full browser run did not finish: another project's tests kept the disk busy. The one complete run passed except for the renaming check, which looked too early; the new name was there in the feed and the screenshots.
- A real KOReader, real phones, screen readers, the Docker image, arm64, and the migration on a large database.

## Decisions
- "My bookshelf" in the menu became "My shelves"; the automatic list is "History" on that page (approved with the mockup).
- Removing a book from the history also ends "reading" for it, but keeps "want to read", "finished" and shelves.
- A KOReader sync updates every visible copy of the file that has a history or a status, else the oldest visible copy.

## Open points
- `ReadingState.Finished` now only says that the position is the end; read `BookStatus` for whether the user finished the book.
