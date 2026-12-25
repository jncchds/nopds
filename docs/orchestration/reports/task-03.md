# T3 report: PDF

Branch `task/03-pdf`, based on `improvements`:
- `d110b39` names of authors, series and genres only for callers who can see one of the books
- `5c65c21` metadata, covers, one re-read of existing PDFs, page sync with KOReader
- `7379236` the web reader, README, release notes
- this report

## What was built
- **Access fix**: author and series names were readable by id without access to any of their books. Genre names in OPDS had the same gap and are fixed too. The bot doesn't look names up.
- **Metadata** (`Nopds.Formats/Pdf`, `PdfParser`): XMP first, then document info. Title, authors, language, year. Junk ("Microsoft Word - Document1.doc", "Administrator") falls back to the file name; Cyrillic saved in the wrong code page is repaired. Limits: 64 MB read, 10 s. A PDF that is locked, broken or over the limits keeps its file name and never stops a scan.
- **Covers**: page 1 through `CoverService`, at most 800×1200, 256 MB read, 20 s. PDFium calls are serialized. A failure means no cover.
- **Existing PDFs**: new column `books.ParserVersion`. The next scan reads books with an older version once, keeping rows, positions and shelf entries. Books from INPX are left alone. Raising `PdfParser.Version` later repeats this.
- **Reader** (`components/reader`): `PdfReader` with pdf.js, loaded only for PDFs. `ReaderFrame` and `useReaderProgress` now hold the header, footer, contents, notice and saving for both readers.
  - Arrows, side buttons and swipes turn pages; Page Up/Down and space move by a screen. Swipes are off while the page is wider than the window.
  - Fit to width is the default; the percentage between the zoom buttons returns to it.
  - Dark theme: pages are inverted, with a remembered button for the original colors.
  - Document scripts don't run, forms are display only, external links open with `noopener noreferrer nofollow`.
  - Locked PDFs, and a reader that can't be loaded, show a message.
- **Loading**: PDFs up to 5 MB load whole, so they stay readable offline. Bigger ones load by HTTP range. Books inside ZIPs load whole.
- **Position**: the page number is both the web location and KOReader's position; the server accepts only a plain page number.

No new endpoints. `GET /api/v1/books/{id}/content` answers ranges for plain files; following ranges don't touch the shelf again. Pages changed: `/read/:id`; the book page shows Read for PDFs.

## Dependencies and size
- `bblanchon.PDFium.Linux` (Apache-2.0) with our own small binding. PDFtoImage was not used: it forces a newer SkiaSharp, and gives neither metadata nor limits.
- `pdfjs-dist` (Apache-2.0).
- **Image growth, from publish output, not from a built image**: about 15 MB uncompressed per architecture: 8.3 MB `libpdfium.so`, 6.6 MB web files including their compressed copies.
- `npm ci` gets larger in the build stage: pdf.js has an optional canvas package. It doesn't reach the image.

## Tests
Added: parser and cover tests (48 cases), `PdfTests` (re-read once and only once, covers, ranges, shelf, OPDS, KOReader both ways, access), KOReader position cases, and vitest for page positions, swipes and range loading. On GitHub, on the last code commit: .NET 148 of 148, web 36 of 36.

## Verified at runtime
Published x64 build, scratch PostgreSQL, headless Chrome, generated PDFs:
- Scan, titles, authors and covers, including Cyrillic, junk metadata and both encrypted samples.
- Keys, buttons, swipes, contents, zoom, reopening at the page, KOReader pull and push through curl-style requests, the "read elsewhere" notice, locked file, missing reader chunk.
- An 80 MB, 300-page PDF:

| Page tree | Loaded to open | Requests |
|---|---|---|
| Grouped, as most programs write it | 0.8 MB | 15 |
| Flat, one level (worst case) | 10.1 MB | 305 |

pdf.js reads every top-level page object when it opens a file, hence the second row. With the first chunk size of 256 KB it loaded all 75 MB; the chunk is now 32 KB.

## Not verified
- **The Docker image was not built**: 2.4 to 6.3 GB free, under the 8 GB limit. The library's needs (glibc 2.17 or older, libgcc, libm) fit the runtime base image, but it wasn't loaded there.
- arm64: the published files contain the right `libpdfium.so`; it was not run.
- Selecting text by hand, reading offline, real phones, and a real KOReader. The text layer is there, and KOReader's format was checked in its source.
- The Telegram card: read in code only. It shows title, authors and format for any book, and has no cover for any format.

## Open points
- PDFium runs inside the server process on files users upload. A crash in it would stop the server; limits and serialization reduce the risk but don't remove it. Isolating it would need a separate process.
- PDFs over 5 MB aren't available offline.
- Series in Calibre's XMP isn't read.
- Only the Linux library is referenced: on Windows or macOS, PDFs get no metadata or cover.
- After an update, a browser still on the old version may have to accept the update before it can open PDFs; the message says so.
