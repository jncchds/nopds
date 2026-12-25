# T2 report: search

Branch `task/02-search`, based on `improvements`: service, migration, OPDS and bot texts; then web filters and tests; then docs.

## What was built
- **Word search** (`TextMatch.Contains`): every word must be in the title, an author or a series; for authors and series, in the name. Punctuation separates words. Up to 8 words, the longest are kept. Words of one or two letters match only beginnings of words. `Begins` and `Exact` are unchanged.
- **Ranking**: exact title, titles starting with the query, the rest; then title, date, id. `BookQuery.Sort` is now nullable: null means relevance for a word search, an explicit sort wins.
- **Typos**: only when the words match nothing the user can see, trigram similarity in steps (0.7, 0.55, 0.4, 0.3), the first step with hits wins. At most 200 results, scored from at most 1000 candidates. `Page.similar` tells the client; OPDS and the bot say it in the feed title or message.
- **Filters**: `GET /api/v1/books/filters` (languages without region, formats), cached per viewer like the stats. `language=en` also finds `en-US`. `/alphabet/books` takes `language` and `format`, so letter counts agree with the list.
- **Web**: filters on Search and Books in the URL, total found, notice for similar results. Similar authors or series are not shown next to real matches.
- **Hidden duplicates**: the edition is now chosen among the books that match, so `format=fb2` shows the FB2 copy of a book whose EPUB is preferred.

## `books.search_text` (migration `BookSearchText`)
Joining title, authors and series at query time took 1 to 6 s for common words, so their words are stored in one column with a trigram index. `ScanWriter.Fill` sets it on every scan and upload; the migration fills it for existing books, and a test checks that both give the same text.

- **For T4:** any change of title, authors or series must set `Book.SearchText` with `SearchWords.TextOf`.
- On 500 000 books: 94 s for the update and 16 s for the index, about 110 MB more. `DatabaseInitializer` now allows migrations two hours per command; with the default 30 s the app would not have started.

## Speed
500 000 synthetic books, 90 000 authors, 41 000 series, PostgreSQL 17 limited to 700 MB. Median of 3 whole API requests, with other projects keeping the machine at load 12 to 13. The first, uncached request of a kind took up to 2.6 s.

| Request | ms |
|---|---|
| Two words, title and author | 18 to 35 |
| One word in 9 % of the titles, with total | 433 |
| Fragment in 32 % of the books, with total | 735 |
| One letter, with total | 181 |
| Common word, language and format filter | 218 |
| Typo, one hit | 431 (71 in an earlier run) |
| Typo of a very common word | 352 |
| Nothing, not even similar | 23 |
| Books page, language and format filter | 273 |
| Books page, no filter | 1184 |

`EXPLAIN ANALYZE`: two words, `% И%` and the similarity search all use a bitmap scan on `ix_books_search_text_trgm`. Books page without filters: the old duplicate query alone took 13.3 s in one run here; the new page takes 1.2 to 1.6 s, still above a second, because all groups are compared and sorted.

## Tests
Full suites on GitHub are green. New: `SearchTests` (words, order, ranking, paging, typos and flag, filters, private books and library access including similar results, OPDS, rescans, migration), `SearchWordsTests`, and vitest for the search page's choice of results.

## Verified at runtime
Headless Chrome: searches, notice, total, filters in the URL, after reload, cleared, and by keyboard; no sideways scrolling at 390 px. OPDS with curl: words, similar books and authors. Screenshots sent.

**Not verified:** the Telegram bot was only compiled; it uses the same service calls. Real collections: the vocabulary was synthetic.

## Limits and open points
- Swapped letters in short words ("Козбар") are too far for trigrams and find nothing.
- Similar results for a number can be other numbers ("1985" for "1984").
- The number next to an author counts all editions, the books total counts hidden duplicates once. Not new.
- `GET /authors/{id}` and `/series/{id}` return a name without checking access, so names from private uploads can be read by guessing ids. Not new, not changed; worth fixing in this series.
- EF logs a "row limiting without OrderBy" warning for the capped candidate list; that is intended.
- During scripted page loads the browser was signed out a few times, probably by the limit of 20 sign-in and refresh calls a minute; not proven.
