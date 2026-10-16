using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nopds.Domain.Entities;
using Nopds.Formats;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Uploads;

namespace Nopds.Scanner;

/// <summary>Raised when an uploaded file is rejected; <see cref="Code"/> says why.</summary>
public sealed class UploadRejectedException(UploadRejection code, string fileName)
    : Exception($"{code}: {fileName}")
{
    public UploadRejection Code { get; } = code;
    public string FileName { get; } = fileName;
}

public enum UploadRejection
{
    Unsupported,
    Empty,
    TooLarge,
}

/// <summary>
/// Puts files into the upload library for the web app and the Telegram bot alike: checks the type and size,
/// writes to a temporary file, records the owner before the file becomes visible, then queues a scan.
/// </summary>
public sealed class BookUploader(NopdsDbContext db, UploadLibrary uploads, ScanCoordinator scans, ILogger<BookUploader> log)
{
    public bool Enabled => uploads.Enabled;

    public long MaxBytes => uploads.MaxBytes;

    /// <summary>File types the upload library indexes (plus ZIP archives when it scans them).</summary>
    public async Task<string[]> AcceptedExtensionsAsync(CancellationToken ct)
    {
        if (uploads.Id is not { } libraryId)
        {
            return [];
        }

        var lib = await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId).Select(l => new { l.Extensions, l.ScanZip }).FirstOrDefaultAsync(ct);
        if (lib is null)
        {
            return [];
        }

        var list = lib.Extensions.Select(e => e.TrimStart('.').ToLowerInvariant()).ToList();
        if (lib.ScanZip)
        {
            list.Add("zip");
        }

        return list.Distinct().ToArray();
    }

    /// <summary>Throws <see cref="UploadRejectedException"/> when the name or announced size is not acceptable.</summary>
    public async Task CheckAsync(string fileName, long? size, CancellationToken ct)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        if (!(await AcceptedExtensionsAsync(ct)).Contains(ext))
        {
            throw new UploadRejectedException(UploadRejection.Unsupported, fileName);
        }

        if (size == 0)
        {
            throw new UploadRejectedException(UploadRejection.Empty, fileName);
        }

        if (size > MaxBytes)
        {
            throw new UploadRejectedException(UploadRejection.TooLarge, fileName);
        }
    }

    /// <summary>
    /// Saves one file: <paramref name="write"/> copies the content into the given stream, which refuses more than
    /// <see cref="MaxBytes"/>. The scan is not queued yet — call <see cref="Commit"/> once all files of an upload are saved.
    /// </summary>
    public async Task<Upload> SaveAsync(string fileName, Func<Stream, CancellationToken, Task> write, Guid userId, string? userName, bool isPrivate,
        string source, CancellationToken ct)
    {
        if (uploads.Id is not { } libraryId || uploads.RootPath is not { } root)
        {
            throw new InvalidOperationException("Uploads are off.");
        }

        await CheckAsync(fileName, null, ct);
        var name = SafeFileName(fileName);
        var temp = Path.Combine(root, $".upload-{Guid.NewGuid():N}.part");
        try
        {
            long length;
            await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await using (var limited = new LimitedWriteStream(target, MaxBytes))
            {
                try
                {
                    await write(limited, ct);
                }
                catch (LimitExceededException)
                {
                    throw new UploadRejectedException(UploadRejection.TooLarge, fileName);
                }

                length = target.Length;
            }

            if (length == 0)
            {
                throw new UploadRejectedException(UploadRejection.Empty, fileName);
            }

            for (var attempt = 1; ; attempt++)
            {
                var candidate = attempt == 1
                    ? name
                    : $"{Path.GetFileNameWithoutExtension(name)} ({attempt}){Path.GetExtension(name)}";
                var full = BookStorage.FullPath(root, candidate);
                if (File.Exists(full) || await db.Uploads.AnyAsync(u => u.LibraryId == libraryId && u.RelPath == candidate, ct))
                {
                    continue;
                }

                // Ownership is recorded before the file becomes visible, so no scan can see it as a public book first.
                var upload = new Upload
                {
                    LibraryId = libraryId, RelPath = candidate, OriginalName = Truncate(Path.GetFileName(fileName), 512), UserId = userId,
                    IsPrivate = isPrivate, FileSize = length,
                };
                db.Uploads.Add(upload);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException) when (attempt < 100)
                {
                    db.Uploads.Entry(upload).State = EntityState.Detached;
                    continue;
                }

                try
                {
                    File.Move(temp, full);
                }
                catch (IOException) when (attempt < 100)
                {
                    db.Uploads.Remove(upload);
                    await db.SaveChangesAsync(CancellationToken.None);
                    continue;
                }

                log.LogInformation("User {User} uploaded {File} via {Source} ({Privacy})", userName, upload.RelPath, source, isPrivate ? "private" : "public");
                return upload;
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>Queues the scan that turns saved uploads into books.</summary>
    public void Commit(IEnumerable<Upload> saved)
    {
        foreach (var u in saved)
        {
            scans.Enqueue(new ScanRequest(u.LibraryId, u.RelPath, "upload"));
        }

        StatsInvalidation.Invalidate();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Keeps only the file name, without path parts, control or reserved characters.</summary>
    public static string SafeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName.Replace('\\', '/'));
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var chars = name.Select(c => char.IsControl(c) || invalid.Contains(c) ? '_' : c).ToArray();
        name = new string(chars).Trim().TrimStart('.', ' ');
        var ext = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        if (stem.Length == 0)
        {
            stem = "book";
        }

        if (stem.Length > 150)
        {
            stem = stem[..150].TrimEnd();
        }

        return stem + ext.ToLowerInvariant();
    }

    private sealed class LimitExceededException : IOException;

    /// <summary>Write-only pass-through that fails once more than <c>max</c> bytes were written.</summary>
    private sealed class LimitedWriteStream(Stream inner, long max) : Stream
    {
        private long _written;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;

        public override long Position
        {
            get => _written;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Count(count);
            inner.Write(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            Count(buffer.Length);
            await inner.WriteAsync(buffer, ct);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        private void Count(int n)
        {
            _written += n;
            if (_written > max)
            {
                throw new LimitExceededException();
            }
        }

        // The file stream is owned by the caller.
        protected override void Dispose(bool disposing)
        {
        }

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
