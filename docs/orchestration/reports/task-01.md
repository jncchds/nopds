# T1 report: reading fixes

Branch `task/01-reading-fixes`, based on `improvements`.

| Commit | What |
|---|---|
| `05a85a4`, `72b4f04` | Tests workflow, .NET packages 10.0.16, `VERSION` 0.1.6 |
| `8b3f6be` | Progress in both directions, saving, keys, access checks, tests |
| `7a5a50b` | README and release notes |

## Findings, reproduced on the old code
| # | Real? | Seen |
|---|---|---|
| 1 | yes | KOReader at 40 %: the web opened at 0.6 % and saved 0.6 % over it 1.5 s later |
| 2 | yes | after web page turns the kosync answer still held KOReader's 40 % |
| 3 | yes | closed at 3.5 %, the server kept 2.6 % |
| 4 | yes | after a click in the text the arrow keys did nothing |
| 6 | yes | `PUT /progress` answered 200 and `GET` returned progress for a book the user gets 404 for; the mirror picked any copy with the hash, not the one being read. `PUT /shelf/{id}` had the same gap |

Finding 5 (search) belongs to T2 and was not touched.

## What was built
- **`.github/workflows/tests.yml`**: `dotnet test` and the web app (`npm ci`, lint, `lint:i18n`, test, build) on `task/**`, `improvements` and pull requests to `main`. Read-only, no secrets, timeouts, superseded runs cancelled. `docker.yml` is unchanged.
- **`ReadingProgress`** (`src/Nopds.Web/Infrastructure`): the one place that reads and writes positions, for the API and kosync. Saves are serialized per user with a PostgreSQL advisory lock.
- **Migration `ReadingProgressTimes`**: `reading_states.progress_updated_at` and `progress_session`. It dates existing positions, and drops a web location that KOReader had already superseded.
- **Web client** (`src/lib`): `koreaderPosition.ts` (DOM position to and from KOReader's string), `progressSaver.ts` (when to save), `readerKeys.ts`.
- **One new control**: a notice in the reader, "This book was last read elsewhere, at 70 %", with *Stay here* and *Go there*. In all four languages; no new page.

### Endpoints
- `GET /api/v1/progress/{id}`: the newest position. `location` (web) or `koreaderPosition` (KOReader), `progress`, `finished`, `updatedAt`. **`lastOpenedAt` is gone from this answer**; only the reader used the endpoint.
- `PUT /api/v1/progress/{id}`: also takes `session`, `base` (the `updatedAt` last known) and `koreaderPosition`. 409 with the current position when another reader has moved on.
- Both, and `PUT /api/v1/shelf/{id}`, answer 404 for books the user cannot see.

## Rules chosen
- **Newest wins.** KOReader's push is always taken: it asks on the device. A web save names the position it is based on and is refused if another reader saved since. The tab then shows the notice and sends nothing until the user chooses.
- Saves without a `session` (the old client, still cached by the PWA) are unconditional, as before.
- **Only real movement is saved**: page turns, contents and links. Opening, window and font size changes are not.
- **Copies sharing a hash**: a KOReader push updates every visible copy already on the user's shelf; with none there, the oldest visible one is added. A push for an invisible or unknown book is still stored for KOReader itself.

## Web to KOReader: limits
From KOReader's source: it jumps to the `progress` string, an XPointer in reflowable books and a page number in paged ones, and ignores the percentage when a string is present. A string it cannot resolve leads to the start of the book.

- Only EPUB/KEPUB opened natively are published. FB2, MOBI, CBZ and converted books keep web progress on the web; from KOReader they open by percentage.
- EPUB chapters with broken XHTML are not published: both sides repair them differently.
- Where KOReader may count text differently (blank text before the node, `pre`, CDATA), the string names the paragraph, not the character.
- In a paragraph whose source might exceed KOReader's 8192-character text limit, the offset stops at a safe value: for Cyrillic that is about 880 characters in, so a longer paragraph may open a page early.
- KOReader's fragment numbers follow versions since January 2024; older ones skip spine items that are not XHTML, which shifts numbers in the rare books that have them.
- KOReader must match documents by *Binary* (its default), not by file name.

## Tests
- `dotnet test`: 43 passed, 15 of them new (`ReadingProgressTests`), on GitHub. Not run locally.
- vitest: 21 passed, the project's first web tests.

## Verified at runtime
Headless Chrome and a scripted kosync client against a scratch database that already held progress from the old version:
- 40 % from KOReader opens at 40.3 % and stays 40 % on the server, also after a resize and a font change;
- a KOReader string opens the exact paragraph;
- a page turn followed at once by the back link, or by closing the tab, is kept; the back-link case was also checked in the kosync answer, and the string sent there leads back to the same page;
- arrows and space work after a click in the text and across chapters; Shift+arrow still selects;
- stale tab: notice shown, nothing overwritten, both buttons work;
- FB2 opens by percentage, saves and reopens in place. MOBI opens by percentage.

**Not verified:** a real KOReader. The strings follow its source and round-trip in our code only. MOBI saving and reopening was not completed (see below). Touch and other browsers were not tried.

## Notes and open points
- The old packages no longer built: new security advisories against 10.0.12 are errors here, so `main` has the same problem until this is merged. `Microsoft.Bcl.Cryptography` only comes in through others and is raised by transitive pinning.
- `npm ci` reports 17 advisories in web packages (2 critical). Not looked into; worth a pass in T9.
- The test MOBI has one 927 KB section, and the reader took 11 to 40 s to open in the middle of it on this machine, from a web location as well as from a percentage. That is the reader library's layout, not new. Something for T6.
- If the server processes two saves of one tab in the wrong order (a slow one, then the save on close), the older could win. Rare, and at most one page turn.
