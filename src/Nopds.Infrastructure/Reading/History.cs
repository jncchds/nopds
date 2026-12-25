using Microsoft.EntityFrameworkCore;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Data;

namespace Nopds.Infrastructure.Reading;

/// <summary>The automatic list of books a user opened, downloaded or sent.</summary>
public static class History
{
    public static async Task TouchAsync(NopdsDbContext db, Guid userId, long bookId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var updated = await db.ReadingStates.Where(r => r.UserId == userId && r.BookId == bookId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LastOpenedAt, now), ct);
        if (updated == 0)
        {
            db.ReadingStates.Add(new ReadingState { UserId = userId, BookId = bookId, AddedAt = now, LastOpenedAt = now });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Concurrent insert of the same entry.
            }
        }
    }
}
