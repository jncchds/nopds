using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Data;

namespace Nopds.Infrastructure.Reading;

public enum ShelfResult
{
    Ok,

    /// <summary>No such shelf, or somebody else's.</summary>
    NotFound,
    NameInvalid,
    NameTaken,
    TooManyShelves,
    ShelfFull,
}

/// <summary>
/// Changes to a user's statuses and shelves. Callers check that the user may see the books they add;
/// what the user sees is read through the catalog.
/// </summary>
public sealed class UserShelves(NopdsDbContext db)
{
    /// <summary>One change per user at a time to positions, statuses and shelves, so checks and writes belong together.</summary>
    public static async Task<IDbContextTransaction> LockAsync(NopdsDbContext db, Guid userId, CancellationToken ct)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"progress:" + userId}, 0))", ct);
        return tx;
    }

    public async Task SetStatusAsync(Guid userId, long bookId, ReadingStatus status, CancellationToken ct = default)
    {
        await using var tx = await LockAsync(db, userId, ct);
        await SetAsync(userId, bookId, status, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Takes the book off "want to read"; another status stays.</summary>
    public async Task UnplanAsync(Guid userId, long bookId, CancellationToken ct = default)
    {
        await using var tx = await LockAsync(db, userId, ct);
        if (await db.BookStatuses.AnyAsync(s => s.UserId == userId && s.BookId == bookId && s.Status == ReadingStatus.WantToRead, ct))
        {
            await SetAsync(userId, bookId, ReadingStatus.None, ct);
        }

        await tx.CommitAsync(ct);
    }

    private async Task SetAsync(Guid userId, long bookId, ReadingStatus status, CancellationToken ct)
    {
        var row = await db.BookStatuses.FirstOrDefaultAsync(s => s.UserId == userId && s.BookId == bookId, ct);
        if (row is null)
        {
            row = new BookStatus { UserId = userId, BookId = bookId };
            db.BookStatuses.Add(row);
        }

        row.Status = status;
        row.ByHand = true;
        row.ChangedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Removes one book, or all, from the history together with the positions. "Reading" goes too, as it means a place in
    /// the book; plans and finished books stay.
    /// </summary>
    public async Task ForgetHistoryAsync(Guid userId, long? bookId, CancellationToken ct = default)
    {
        await using var tx = await LockAsync(db, userId, ct);
        var states = db.ReadingStates.Where(r => r.UserId == userId && (bookId == null || r.BookId == bookId));
        await db.BookStatuses.Where(s => s.UserId == userId && s.Status == ReadingStatus.Reading && states.Any(r => r.BookId == s.BookId)).ExecuteDeleteAsync(ct);
        await states.ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Adds a shelf after the others, with <paramref name="bookId"/> on it if given.</summary>
    public async Task<(ShelfResult Result, long Id)> CreateAsync(Guid userId, string? name, long? bookId, CancellationToken ct = default)
    {
        if (CleanName(name) is not { } clean)
        {
            return (ShelfResult.NameInvalid, 0);
        }

        await using var tx = await LockAsync(db, userId, ct);
        var shelves = await db.Shelves.Where(s => s.UserId == userId).Select(s => new { s.NameKey, s.Position }).ToListAsync(ct);
        if (shelves.Any(s => s.NameKey == Key(clean)))
        {
            return (ShelfResult.NameTaken, 0);
        }

        if (shelves.Count >= Shelf.MaxPerUser)
        {
            return (ShelfResult.TooManyShelves, 0);
        }

        var now = DateTimeOffset.UtcNow;
        var shelf = new Shelf
        {
            UserId = userId,
            Name = clean,
            NameKey = Key(clean),
            Position = shelves.Count == 0 ? 0 : shelves.Max(s => s.Position) + 1,
            CreatedAt = now,
        };
        if (bookId is { } book)
        {
            shelf.Books.Add(new ShelfBook { BookId = book, AddedAt = now });
        }

        db.Shelves.Add(shelf);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (ShelfResult.Ok, shelf.Id);
    }

    public async Task<ShelfResult> RenameAsync(Guid userId, long id, string? name, CancellationToken ct = default)
    {
        await using var tx = await LockAsync(db, userId, ct);
        if (await db.Shelves.FirstOrDefaultAsync(s => s.Id == id && s.UserId == userId, ct) is not { } shelf)
        {
            return ShelfResult.NotFound;
        }

        if (CleanName(name) is not { } clean)
        {
            return ShelfResult.NameInvalid;
        }

        var key = Key(clean);
        if (await db.Shelves.AnyAsync(s => s.UserId == userId && s.Id != id && s.NameKey == key, ct))
        {
            return ShelfResult.NameTaken;
        }

        (shelf.Name, shelf.NameKey) = (clean, key);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ShelfResult.Ok;
    }

    public async Task<ShelfResult> DeleteAsync(Guid userId, long id, CancellationToken ct = default) =>
        await db.Shelves.Where(s => s.Id == id && s.UserId == userId).ExecuteDeleteAsync(ct) > 0 ? ShelfResult.Ok : ShelfResult.NotFound;

    /// <summary>Puts the named shelves first, in this order; shelves left out (made meanwhile elsewhere) follow as they were.</summary>
    public async Task<ShelfResult> OrderAsync(Guid userId, IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        await using var tx = await LockAsync(db, userId, ct);
        var shelves = await db.Shelves.Where(s => s.UserId == userId).OrderBy(s => s.Position).ThenBy(s => s.Id).ToListAsync(ct);
        if (ids.Except(shelves.Select(s => s.Id)).Any())
        {
            return ShelfResult.NotFound;
        }

        var wanted = ids.Distinct().ToList();
        var position = 0;
        foreach (var shelf in shelves.OrderBy(s => wanted.IndexOf(s.Id) is >= 0 and var i ? i : int.MaxValue))
        {
            shelf.Position = position++;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ShelfResult.Ok;
    }

    public async Task<ShelfResult> AddAsync(Guid userId, long id, long bookId, CancellationToken ct = default)
    {
        await using var tx = await LockAsync(db, userId, ct);
        if (!await db.Shelves.AnyAsync(s => s.Id == id && s.UserId == userId, ct))
        {
            return ShelfResult.NotFound;
        }

        if (await db.ShelfBooks.AnyAsync(x => x.ShelfId == id && x.BookId == bookId, ct))
        {
            return ShelfResult.Ok;
        }

        if (await db.ShelfBooks.CountAsync(x => x.ShelfId == id, ct) >= Shelf.MaxBooks)
        {
            return ShelfResult.ShelfFull;
        }

        db.ShelfBooks.Add(new ShelfBook { ShelfId = id, BookId = bookId, AddedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ShelfResult.Ok;
    }

    public async Task<ShelfResult> RemoveAsync(Guid userId, long id, IReadOnlyCollection<long> bookIds, CancellationToken ct = default)
    {
        if (!await db.Shelves.AnyAsync(s => s.Id == id && s.UserId == userId, ct))
        {
            return ShelfResult.NotFound;
        }

        await db.ShelfBooks.Where(x => x.ShelfId == id && bookIds.Contains(x.BookId)).ExecuteDeleteAsync(ct);
        return ShelfResult.Ok;
    }

    /// <summary>The name on one line without surrounding spaces; null when nothing is left or it is too long.</summary>
    private static string? CleanName(string? name)
    {
        var words = new string((name ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var clean = string.Join(' ', words).Normalize(NormalizationForm.FormC);
        return clean.Length is > 0 and <= Shelf.MaxName ? clean : null;
    }

    private static string Key(string name) => name.ToUpperInvariant().ToLowerInvariant();
}
