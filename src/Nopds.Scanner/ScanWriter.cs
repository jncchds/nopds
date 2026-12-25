using Microsoft.EntityFrameworkCore;
using Nopds.Domain.Entities;
using Nopds.Domain.Text;
using Nopds.Formats;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Genres;

namespace Nopds.Scanner;

/// <summary>A parsed (or INPX-described) book ready to be stored.</summary>
public sealed record BookRecord(
    long? ExistingId,
    BookContainer Container,
    string RelPath,
    string? EntryName,
    string FileName,
    string Format,
    long FileSize,
    DateTimeOffset? FileMtime,
    string CatalogPath,
    CatalogType CatalogType,
    BookMetadata Meta,
    string? KoreaderHash,
    long? ContentHash,
    short ParserVersion = 0);

/// <summary>
/// Single-writer persistence for one scan: creates catalogs and stores books in batches, with people's corrections
/// (<see cref="BookEdit"/>) on top of what the files say. Safe when other libraries scan or somebody edits at the same time.
/// </summary>
internal sealed class ScanWriter(IDbContextFactory<NopdsDbContext> dbFactory, GenreCatalog genreCatalog, int libraryId)
{
    private sealed record CatalogInfo(long Id, CatalogType Type, long Size, DateTimeOffset? Mtime);

    private readonly Dictionary<string, CatalogInfo> _catalogs = new(StringComparer.Ordinal);
    private readonly BookFieldsWriter _fields = new(genreCatalog);

    public IReadOnlyDictionary<string, long> CatalogIds => _catalogs.ToDictionary(kv => kv.Key, kv => kv.Value.Id);

    public async Task LoadAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        foreach (var c in await db.Catalogs.AsNoTracking().Where(c => c.LibraryId == libraryId)
                     .Select(c => new { c.Path, c.Id, c.Type, c.Size, c.Mtime }).ToListAsync(ct))
        {
            _catalogs[c.Path] = new CatalogInfo(c.Id, c.Type, c.Size, c.Mtime);
        }
    }

    /// <summary>Returns true when the catalog exists with the same size and mtime (unchanged archive/index).</summary>
    public bool IsUnchanged(string path, long size, DateTimeOffset? mtime) =>
        _catalogs.TryGetValue(path, out var c) && c.Size == size && (mtime is null || c.Mtime is null || Math.Abs((c.Mtime.Value - mtime.Value).TotalSeconds) < 2);

    public bool HasCatalog(string path) => _catalogs.ContainsKey(path);

    public async Task<long> EnsureCatalogAsync(string path, CatalogType type, long size = 0, DateTimeOffset? mtime = null, CancellationToken ct = default)
    {
        if (_catalogs.TryGetValue(path, out var existing))
        {
            if (type != CatalogType.Directory && (existing.Size != size || existing.Mtime != mtime))
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                await db.Catalogs.Where(c => c.Id == existing.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Size, size).SetProperty(c => c.Mtime, mtime).SetProperty(c => c.Type, type), ct);
                _catalogs[path] = existing with { Size = size, Mtime = mtime, Type = type };
            }

            return existing.Id;
        }

        long? parentId = null;
        if (path != ".")
        {
            var slash = path.LastIndexOf('/');
            var parentPath = slash < 0 ? "." : path[..slash];
            var parentType = _catalogs.TryGetValue(parentPath, out var p) ? p.Type : CatalogType.Directory;
            parentId = await EnsureCatalogAsync(parentPath, parentType, ct: ct);
        }

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var name = path == "." ? "." : path[(path.LastIndexOf('/') + 1)..];
            var catalog = new Catalog
            {
                LibraryId = libraryId,
                ParentId = parentId,
                Name = TextNormalizer.Truncate(name, 512),
                Path = path,
                Type = type,
                Size = size,
                Mtime = mtime,
            };
            db.Catalogs.Add(catalog);
            await db.SaveChangesAsync(ct);
            _catalogs[path] = new CatalogInfo(catalog.Id, type, size, mtime);
            return catalog.Id;
        }
    }

    public async Task WriteAsync(IReadOnlyList<BookRecord> batch, ScanProgress progress, CancellationToken ct)
    {
        if (batch.Count == 0)
        {
            return;
        }

        var catalogIds = new Dictionary<string, long>();
        foreach (var r in batch)
        {
            if (!catalogIds.ContainsKey(r.CatalogPath))
            {
                catalogIds[r.CatalogPath] = await EnsureCatalogAsync(r.CatalogPath, r.CatalogType, ct: ct);
            }
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var (added, updated) = await StoreAsync(batch, catalogIds, ct);
                Interlocked.Add(ref progress.BooksAdded, added);
                Interlocked.Add(ref progress.BooksUpdated, updated);
                return;
            }
            catch (Exception ex)
            {
                _fields.Forget();
                if (attempt == 3 || !BookFieldsWriter.IsCollision(ex))
                {
                    throw;
                }
            }
        }
    }

    private async Task<(int Added, int Updated)> StoreAsync(IReadOnlyList<BookRecord> batch, Dictionary<string, long> catalogIds, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // An edit saved while this batch was being read is either finished before the lock, and seen below, or waits for it.
        var updateIds = batch.Where(r => r.ExistingId is not null).Select(r => r.ExistingId!.Value).ToArray();
        var existing = new Dictionary<long, Book>();
        if (updateIds.Length > 0)
        {
            await db.Database.ExecuteSqlAsync($"SELECT id FROM books WHERE id = ANY({updateIds}) ORDER BY id FOR UPDATE", ct);
            existing = await db.Books.Where(b => updateIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
        }

        var paths = batch.Select(r => r.RelPath).Distinct().ToArray();
        var edits = await db.BookEdits.Where(e => e.LibraryId == libraryId && paths.Contains(e.RelPath)).ToDictionaryAsync(e => (e.RelPath, e.EntryName), ct);

        await _fields.LoadGenresAsync(db, ct);
        var newGenres = batch.Where(AcceptsUnknownGenres).SelectMany(r => r.Meta.Genres).Select(BookFieldsWriter.NormalizeGenre).ToHashSet();
        var books = new List<(BookRecord Record, BookFields Fields, BookEdit? Edit)>();
        foreach (var r in batch)
        {
            var fields = FromFile(r, g => _fields.IsKnownGenre(g) || newGenres.Contains(g));
            if (edits.TryGetValue((r.RelPath, r.EntryName), out var edit))
            {
                edit.Original = fields;
                fields = edit.Merged;
            }

            books.Add((r, fields, edit));
        }

        await _fields.EnsureAsync(db, books.Select(b => b.Fields).ToList(), ct);
        if (updateIds.Length > 0)
        {
            await db.BookAuthors.Where(x => updateIds.Contains(x.BookId)).ExecuteDeleteAsync(ct);
            await db.BookGenres.Where(x => updateIds.Contains(x.BookId)).ExecuteDeleteAsync(ct);
            await db.BookSeries.Where(x => updateIds.Contains(x.BookId)).ExecuteDeleteAsync(ct);
        }

        int added = 0, updated = 0;
        foreach (var (r, fields, edit) in books)
        {
            Book book;
            if (r.ExistingId is { } id && existing.TryGetValue(id, out var found))
            {
                book = found;
                book.CoverVersion++;
                updated++;
            }
            else
            {
                book = new Book { RelPath = r.RelPath, FileName = r.FileName, Format = r.Format, Title = "", SearchTitle = "" };
                db.Books.Add(book);
                added++;
            }

            FillFile(book, r, catalogIds[r.CatalogPath]);
            book.Cover = CoverStateOf(edit);
            _fields.Apply(book, fields);
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (added, updated);
    }

    /// <summary>The book's own cover is only known once somebody asks for it.</summary>
    internal static CoverState CoverStateOf(BookEdit? edit) =>
        edit?.Fields.HasFlag(EditedFields.Cover) != true ? CoverState.Unknown : edit.CoverFile is null ? CoverState.None : CoverState.Present;

    /// <summary>What the file says, within the limits of the catalog.</summary>
    private static BookFields FromFile(BookRecord r, Func<string, bool> knownGenre)
    {
        var m = r.Meta;
        var title = TextNormalizer.Strip(m.Title);
        if (title.Length == 0)
        {
            title = Path.GetFileNameWithoutExtension(r.FileName);
        }

        return new BookFields(
            TextNormalizer.Truncate(title, 512),
            m.Authors.Select(a => TextNormalizer.Truncate(a, 256)).Distinct().ToList(),
            m.Series.DistinctBy(s => s.Name).Select(s => new SeriesEntry(TextNormalizer.Truncate(s.Name, 256), s.Number)).ToList(),
            m.Genres.Select(BookFieldsWriter.NormalizeGenre).Distinct().Where(g => g.Length > 0 && knownGenre(g)).ToList(),
            string.IsNullOrEmpty(m.Lang) ? null : TextNormalizer.Truncate(m.Lang.ToLowerInvariant(), 16),
            string.IsNullOrEmpty(m.DocDate) ? null : TextNormalizer.Truncate(m.DocDate, 32),
            string.IsNullOrEmpty(m.Annotation) ? null : TextNormalizer.Truncate(m.Annotation, 10000));
    }

    /// <summary>What people can't change: where the book is and what its bytes are.</summary>
    private void FillFile(Book book, BookRecord r, long catalogId)
    {
        book.LibraryId = libraryId;
        book.CatalogId = catalogId;
        book.Container = r.Container;
        book.RelPath = r.RelPath;
        book.EntryName = r.EntryName;
        book.FileName = TextNormalizer.Truncate(r.FileName, 512);
        book.Format = TextNormalizer.Truncate(r.Format, 16);
        book.FileSize = r.FileSize;
        book.FileMtime = r.FileMtime;
        book.ContentHash = r.ContentHash;
        book.KoreaderHash = r.KoreaderHash;
        book.ParserVersion = r.ParserVersion;
        book.DeletedAt = null;
    }

    /// <summary>
    /// FB2/INPX genres are codes and are kept even when unknown; EPUB/MOBI subjects are free text,
    /// so they only count when they happen to match a known genre code.
    /// </summary>
    private static bool AcceptsUnknownGenres(BookRecord r) => r.Format == "fb2" || r.Container == BookContainer.Inpx;
}
