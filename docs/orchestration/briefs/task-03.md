# T3 (PDF)

Read `docs/orchestration/briefs/common.md` first, then `reports/task-01.md` and `reports/task-02.md`. Worktree `.claude/worktrees/task-03`, branch `task/03-pdf`.

## Goal
PDFs are full members of the library: real title and author, a cover, and reading in the browser with a saved position. Today they are indexed by file name only.

## Scope
1. **First, a small access fix** (own commit): `GET /authors/{id}` and `GET /series/{id}` return a name without checking that the user may see any of its books, so names from private uploads can be read by guessing ids. Answer 404 then. Check the OPDS and bot counterparts for the same gap. Add tests.
2. **Metadata.** A PDF parser for title, authors, language, date and subject, from XMP and the document information. PDF metadata is often junk ("Microsoft Word - doc1.docx", "untitled", a scanner's name, a bare file name): detect that and fall back to the file name as now. Encrypted, broken and huge files must not fail or stall a scan: bounded time and memory, no loading of whole large files when it can be avoided.
3. **Covers.** Render page 1 through the existing `CoverService` flow (on demand, cached). Suggested: PDFium through `PDFtoImage`, which goes with the SkiaSharp already used. PDFium isn't thread-safe, so serialize it, bound the pixel size, and make failures end as "no cover". Check that the native libraries exist for linux-x64 and linux-arm64 and load in the runtime image's base; report how much the image grows.
4. **PDFs already in the library.** Incremental scans skip unchanged files, so existing PDFs would never get their metadata. Make them get parsed once after the upgrade, on the next scan, without re-reading everything else and without a full rescan every time. Uploads, shelves and reading positions must survive (same book rows).
5. **Reader.** Open PDFs in the existing reader route with `pdfjs-dist`, loaded only when needed and left out of the PWA precache. Same header and footer as now; for PDF the size buttons zoom, plus fit to width as the default. Page turning by keys, buttons and swipe, contents from the PDF outline, selectable text, sensible in dark mode. Render only the pages near the current one. Use HTTP range requests so a 200 MB PDF opens without downloading all of it (`/content` must allow it with the access token; books inside ZIP files can load whole).
   pdf.js runs untrusted files: keep its script evaluation off, don't run scripts in the document, and open external links with `noopener`.
6. **Position.** Save through T1's `ReadingProgress`: page as the web location and page/pages as progress. KOReader uses a plain page number as the position for PDFs, so sync both ways: extend `IsKoreaderPosition` and the format check for `pdf`, and validate the number.
7. The PDF type everywhere it matters: the Read button, OPDS entries with covers and authors, the Telegram card.

## Tests
Parser tests with small generated PDFs (good metadata, junk, none, Cyrillic, encrypted, truncated); cover test; existing PDFs parsed once and only once; kosync both ways for a PDF; the access fix. vitest for the position logic. All existing tests pass.

## Runtime check
Scan a folder with a few PDFs, look at covers and details, read one in headless Chrome (keys, contents, zoom, reopen at the page, KOReader push simulated with curl). Check a large PDF (generate one of 50 MB or more) opens through range requests. Verify the native library on arm64 at least by checking the published files.

**Disk is tight (about 5 GB free).** Check `df -h /` first. Don't build the Docker image here if less than 8 GB is free; say so in the report instead.

## UI
The reader keeps its layout, so no mockups. Send screenshots of a PDF in the reader and of its book page (1280 and 390 px, light and dark).

## Docs
README (features, formats), release notes.
