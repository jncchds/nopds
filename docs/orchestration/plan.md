# Plan: improvements series

Integration branch `improvements`, one draft PR to `main`. Tasks run one at a time, in order.

## User's decisions
- Build everything on the improvement list.
- **Send to Kindle is available only when mail settings are filled in**: otherwise no button, no menu entry, no Kindle field in Settings, and the endpoint refuses.

## Orchestrator's defaults (the user may change them)
- Everything ships as one version, 0.1.6.
- Metadata edits: admins edit any book, uploaders edit their own uploads. Book files are never modified.
- Books that share a KOReader hash or are private: progress only ever touches books the user can see.
- Old local files (`sopds/`, `data/logs`, `node_modules`) are not deleted by this series.

## Task series
| Task | What | Brief |
|---|---|---|
| T1 | Reading progress and reader fixes; CI workflow for branches; web tests | `briefs/task-01.md` |
| T2 | Search: all words across title, author and series; typo tolerance; language and format filters | `briefs/task-02.md` |
| T3 | PDF: metadata, covers, reading in the browser | `briefs/task-03.md` |
| T4 | Metadata editing that survives rescans, including covers | `briefs/task-04.md` |
| T5 | Named shelves, want to read / reading / finished | `briefs/task-05.md` |
| T6 | Reader comfort: bookmarks, highlights, search in book, font, margins, sepia, scroll mode | `briefs/task-06.md` |
| T7 | Mail settings and send to Kindle / email | `briefs/task-07.md` |
| T8 | Follow authors and series, notices through Telegram (and mail when configured) | `briefs/task-08.md` |
| T9 | End-to-end check, polish, README (screenshots, backup and restore), PR description | `briefs/task-09.md` |

## Findings behind T1 and T2 (from reading the code, not reproduced yet)
1. `Reader.tsx` opens at `progress.location` only. KOReader progress has a percentage and no location, so the book opens at the start, and the first `relocate` then saves about 0 % over it. When a web location already exists, a newer KOReader percentage is ignored too.
2. Web progress never reaches `koreader_progress`, so KOReader does not see it.
3. The 1.5 s save timer is cleared on unmount: closing the reader soon after a page turn loses it.
4. The key listener is on the outer `window`; the book lives in an iframe, so arrow keys probably stop after a click in the text.
5. Search matches the whole query as one substring against titles, authors and series separately, so "Cook Coma" finds nothing.
6. The kosync mirror picks any book with that hash, without checking the user may see it; `PUT /progress/{id}` has the same gap.
