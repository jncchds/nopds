using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nopds.Domain.Entities;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;
using Nopds.Scanner;
using Nopds.Web.Auth;
using Nopds.Web.Infrastructure;

namespace Nopds.Web.Endpoints;

/// <summary>Book uploads into the shared upload library, and their privacy.</summary>
public static class UploadEndpoints
{
    /// <param name="BookId">The scanned book; null until the scan has picked the file up (or when the file is missing).</param>
    public sealed record UploadDto(long Id, string FileName, string RelPath, long FileSize, bool IsPrivate, DateTimeOffset UploadedAt,
        string? UploadedBy, bool Mine, long? BookId, string? Title, bool Missing);

    public sealed record PrivacyInput(bool IsPrivate);

    /// <param name="maxMegabytes">Upper bound for one request (all files of one upload together).</param>
    public static void MapUploadEndpoints(this IEndpointRouteBuilder api, int maxMegabytes)
    {
        var maxRequestBytes = Math.Max(1, maxMegabytes) * 1024L * 1024;
        var g = api.MapGroup("/uploads").RequireAuthorization(Policies.User);

        // Own uploads; admins may list everyone's with ?all=true.
        g.MapGet("", async (bool? all, CurrentUser user, NopdsDbContext db, CancellationToken ct) =>
        {
            var q = db.Uploads.AsNoTracking();
            if (!(all == true && user.IsAdmin))
            {
                q = q.Where(u => u.UserId == user.Id);
            }

            var rows = await q.OrderByDescending(u => u.UploadedAt).Take(500).ToListAsync(ct);
            return await ToDtosAsync(db, rows, user, ct);
        });

        g.MapPost("", async ([FromForm] IFormFileCollection files, [FromForm] bool? isPrivate, CurrentUser user, BookUploader uploader,
            NopdsDbContext db, CancellationToken ct) =>
        {
            if (!uploader.Enabled)
            {
                return Results.NotFound();
            }

            if (files.Count == 0)
            {
                return Results.BadRequest(new { error = "No file." });
            }

            var saved = new List<Upload>();
            try
            {
                foreach (var f in files)
                {
                    await uploader.CheckAsync(f.FileName, f.Length, ct);
                }

                foreach (var f in files)
                {
                    saved.Add(await uploader.SaveAsync(f.FileName, (s, c) => f.CopyToAsync(s, c), user.Id!.Value, user.Name, isPrivate == true, "web", ct));
                }
            }
            catch (UploadRejectedException ex)
            {
                uploader.Commit(saved);
                return Results.BadRequest(new { error = ex.Code switch
                {
                    UploadRejection.Empty => $"File is empty: {ex.FileName}",
                    UploadRejection.TooLarge => $"File is too large: {ex.FileName}",
                    _ => $"Unsupported file type: {ex.FileName}",
                } });
            }

            uploader.Commit(saved);
            return Results.Ok(await ToDtosAsync(db, saved, user, ct));
        })
        .DisableAntiforgery()
        .WithMetadata(new RequestSizeLimitAttribute(maxRequestBytes))
        .WithFormOptions(multipartBodyLengthLimit: maxRequestBytes);

        // Uploader or admin toggles who sees the book.
        g.MapPut("/{id:long}", async (long id, PrivacyInput input, CurrentUser user, NopdsDbContext db, CancellationToken ct) =>
        {
            var upload = await db.Uploads.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (upload is null || (!user.IsAdmin && upload.UserId != user.Id))
            {
                return Results.NotFound();
            }

            upload.IsPrivate = input.IsPrivate;
            await db.SaveChangesAsync(ct);
            StatsInvalidation.Invalidate();
            return Results.Ok((await ToDtosAsync(db, [upload], user, ct))[0]);
        });
    }

    private static async Task<List<UploadDto>> ToDtosAsync(NopdsDbContext db, List<Upload> rows, CurrentUser user, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var libs = rows.Select(r => r.LibraryId).Distinct().ToList();
        var paths = rows.Select(r => r.RelPath).Distinct().ToList();
        var books = await db.Books.AsNoTracking().Where(b => libs.Contains(b.LibraryId) && paths.Contains(b.RelPath))
            .OrderBy(b => b.Id)
            .Select(b => new { b.Id, b.LibraryId, b.RelPath, b.Title, Deleted = b.DeletedAt != null })
            .ToListAsync(ct);
        var byPath = books.GroupBy(b => (b.LibraryId, b.RelPath)).ToDictionary(x => x.Key, x => x.OrderBy(b => b.Deleted).First());
        var userIds = rows.Where(r => r.UserId is not null).Select(r => r.UserId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UserName, ct);

        return rows.Select(r =>
        {
            byPath.TryGetValue((r.LibraryId, r.RelPath), out var b);
            return new UploadDto(r.Id, r.OriginalName, r.RelPath, r.FileSize, r.IsPrivate, r.UploadedAt,
                r.UserId is { } uid ? names.GetValueOrDefault(uid) : null, r.UserId is not null && r.UserId == user.Id,
                b is { Deleted: false } ? b.Id : null, b?.Title, b?.Deleted == true);
        }).ToList();
    }
}
