# T2 (search)

Read `docs/orchestration/briefs/common.md` first, then `reports/task-01.md`. Worktree `.claude/worktrees/task-02`, branch `task/02-search`.

## Goal
Finding a book works the way people type: words from the title, author and series in any order, small typos forgiven, results narrowed by language and format. The same search everywhere: web, OPDS and the Telegram bot.

## Scope
1. **Words, not one phrase.** For `TextMatch.Contains` in `CatalogService.BooksAsync`: split the normalized query into words; every word must match the title, any author or any series ("Cook Coma", "Кобзар Шевченко"). Authors and series: every word must be in the name, in any order. `Begins` and `Exact` stay as they are: the alphabet and SimpleOPDS URLs depend on them. Bound the number of words, and keep one- and two-letter words from causing full scans where you can.
2. **Ranking for searches**: exact title, then title starts with the query, then the rest. Paging must stay stable. An explicit sort still wins.
3. **Typos.** Only when the exact search finds nothing, fall back to trigram similarity (`pg_trgm` is installed) for books, authors and series, and tell the client, so the web can say that these are similar results. Don't mix fuzzy hits into normal results.
4. **Filters on the web**: language and format on the search page and the Books page, kept in the URL. `/books` already takes `language` and `format`; add what the UI needs to list the values that exist within the user's scope (cached like the stats, invalidated by scans). Search page: also the total number of books found.
5. **OPDS and Telegram** get 1 to 3 through the shared service; feeds and URLs keep their shape.
6. Duplicates, private uploads and library access keep working in every new query, including the fuzzy one and the filter values.

## Speed
INPX collections hold 500 000 books and more. Seed a scratch database with about that many synthetic rows (Cyrillic and Latin, generated with SQL), and give timings and `EXPLAIN ANALYZE` highlights in the report for: two words across title and author, one common word, a very short word, no result with the fuzzy fallback, and filters. Aim for well under a second on this machine; add an index or a denormalised search column only if the numbers call for it, and if so keep it correct on rescans.

**Disk is tight (about 5 GB free, shared with other projects).** Check `df -h /` before seeding, keep the scratch database under about 1.5 GB, and remove its volume as soon as you're done.

## Tests
Integration tests: words across fields and orders, ranking, stable paging, the fallback and its flag, filters, private books never shown by any path, OPDS search. All existing tests pass.

## Runtime check
Search and filters in headless Chrome, plus an OPDS search with curl.

## UI
Small controls in existing pages, so no mockups. Send screenshots of the search and Books pages (1280 and 390 px, light and dark).

## Docs
README feature line and release notes.
