using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nopds.Conversion;
using Nopds.Domain.Entities;
using Nopds.Domain.Text;
using Nopds.Formats;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Identity;
using Nopds.Infrastructure.Localization;
using Nopds.Infrastructure.Reading;
using Nopds.Infrastructure.Settings;
using Nopds.Infrastructure.Uploads;

namespace Nopds.Mail;

public enum BookMailState
{
    Queued,
    Sending,

    /// <summary>The mail server took it. Whether it reached the e-reader is not known.</summary>
    Sent,
    Failed,
}

/// <param name="Format">Format of the attachment.</param>
/// <param name="At">When the book was asked for, or since when the state holds.</param>
public sealed record BookMail(long BookId, string Address, string Format, BookMailState State, DateTimeOffset At, MailFailure? Failure = null, long? Size = null, long? Limit = null)
{
    public bool Done => State is BookMailState.Sent or BookMailState.Failed;
}

/// <summary>
/// Sends books to the address each user stored for their e-reader. Requests only join a bounded queue; <see cref="BookMailWorker"/>
/// does the work. What became of a book is kept in memory for a day, so it is forgotten when the server restarts.
/// </summary>
public sealed partial class BookMailer(IServiceScopeFactory scopes, MailStore store, Mailer mailer, ConversionService conversion, SettingsStore settings, ILogger<BookMailer> log)
{
    /// <summary>
    /// What Amazon takes by mail and is a book here: "Learn About Sending Documents to Your Kindle Library", Amazon help page G5WYD9SAF7PGXRNA,
    /// read on 2026-12-25. It lists HTML, RTF, TXT, PDF and EPUB (and images), no Word files, so DOCX goes as EPUB.
    /// Page G7NECT4B4ZWHQ8WV: "Send a total size of 50 MB or less".
    /// </summary>
    private static readonly string[] AsIs = ["epub", "pdf", "txt", "rtf", "html", "htm"];

    public const int MaxPerWindow = 20;
    private const int MaxQueued = 100;
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private sealed record Job(Guid UserId, long BookId, TaskCompletionSource<BookMail> Done);

    private readonly Channel<Job> _queue = Channel.CreateBounded<Job>(new BoundedChannelOptions(MaxQueued) { FullMode = BoundedChannelFullMode.Wait });
    private readonly MemoryCache _mails = new(new MemoryCacheOptions { SizeLimit = 10_000 });
    private readonly MemoryCache _counts = new(new MemoryCacheOptions { SizeLimit = 10_000 });
    private readonly Lock _lock = new();

    public bool Available => store.Current.Configured;

    /// <summary>The format a book is sent in, or null when it can't be sent, also because mail is off.</summary>
    public string? FormatFor(string bookFormat)
    {
        var format = bookFormat.ToLowerInvariant();
        return !Available ? null : AsIs.Contains(format) ? format : conversion.CanConvert(format, "epub") ? "epub" : null;
    }

    /// <summary>The last time the user sent this book.</summary>
    public BookMail? Last(Guid userId, long bookId) => _mails.TryGetValue((userId, bookId), out BookMail? mail) ? mail : null;

    /// <summary>
    /// Puts a book into the queue for the user's own address. The caller has checked that the user may see the book; that is checked again
    /// before sending. A book that is already on its way is not sent twice.
    /// </summary>
    /// <returns>The state, and a task that ends when the book was sent or failed; null when it already failed or was on its way.</returns>
    public (BookMail Mail, Task<BookMail>? Done) Send(Guid userId, string? address, long bookId, string bookFormat, long fileSize)
    {
        var format = FormatFor(bookFormat);
        var mail = new BookMail(bookId, address ?? "", format ?? bookFormat, BookMailState.Queued, DateTimeOffset.UtcNow);
        BookMail Refuse(MailFailure why) => mail with { State = BookMailState.Failed, Failure = why };

        var current = store.Current;
        if (!current.Configured)
        {
            return (Refuse(MailFailure.Off), null);
        }

        if (format is null)
        {
            return (Refuse(MailFailure.Unsupported), null);
        }

        if (!MailAddresses.IsValid(address))
        {
            return (Refuse(MailFailure.NoAddress), null);
        }

        if (format == bookFormat && fileSize > current.MaxAttachmentBytes)
        {
            return (Refuse(MailFailure.TooLarge) with { Size = fileSize, Limit = current.MaxAttachmentBytes }, null);
        }

        lock (_lock)
        {
            if (Last(userId, bookId) is { Done: false } running)
            {
                return (running, null);
            }

            if (!TakeSlot(userId))
            {
                return (Refuse(MailFailure.TooMany), null);
            }

            // Before the job is written: a worker may finish it at once.
            Remember(userId, mail);
            var job = new Job(userId, bookId, new TaskCompletionSource<BookMail>(TaskCreationOptions.RunContinuationsAsynchronously));
            if (_queue.Writer.TryWrite(job))
            {
                return (mail, job.Done.Task);
            }

            _mails.Remove((userId, bookId));
            return (Refuse(MailFailure.Busy), null);
        }
    }

    internal async Task WorkAsync(CancellationToken ct)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(ct))
        {
            BookMail mail;
            try
            {
                mail = await SendAsync(job, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Sending book {Book} failed", job.BookId);
                mail = Failed(job, MailFailure.Error);
            }

            Remember(job.UserId, mail);
            job.Done.TrySetResult(mail);
        }
    }

    /// <summary>Everything is looked up again: rights, address, book and mail settings may have changed while the book waited.</summary>
    private async Task<BookMail> SendAsync(Job job, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<NopdsDbContext>();
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == job.UserId, ct);
        if (user is null || !user.CanSignIn(DateTimeOffset.UtcNow))
        {
            return Failed(job, MailFailure.Missing);
        }

        var s = settings.Current;
        var lang = UiLanguages.Match(user.UiLanguage) ?? UiLanguages.Default;
        var visible = new Scope(user.IsAdmin ? null : sp.GetRequiredService<UploadLibrary>().Extend(user.AllowedLibraryIds), null, false, s.PreferredFormats, lang, user.Id, user.IsAdmin);
        var book = await sp.GetRequiredService<CatalogService>().BookEntityAsync(visible, job.BookId, ct);
        if (book?.Library is null)
        {
            return Failed(job, MailFailure.Missing);
        }

        var current = store.Current;
        if (!current.Configured)
        {
            return Failed(job, MailFailure.Off);
        }

        if (!MailAddresses.IsValid(user.EReaderAddress))
        {
            return Failed(job, MailFailure.NoAddress);
        }

        if (FormatFor(book.Format) is not { } format)
        {
            return Failed(job, MailFailure.Unsupported);
        }

        var mail = new BookMail(book.Id, user.EReaderAddress!, format, BookMailState.Sending, DateTimeOffset.UtcNow);
        Remember(user.Id, mail);
        BookMail TooLarge(long size, long limit) => mail with { State = BookMailState.Failed, Failure = MailFailure.TooLarge, Size = size, Limit = limit, At = DateTimeOffset.UtcNow };

        // A book in an archive is unpacked into memory, so its size is checked first.
        if (format == book.Format && book.FileSize > current.MaxAttachmentBytes)
        {
            return TooLarge(book.FileSize, current.MaxAttachmentBytes);
        }

        var (content, failure) = await OpenAsync(book, format, ct);
        if (content is null)
        {
            return Failed(job, failure) with { Address = mail.Address, Format = format };
        }

        MailResult result;
        await using (content)
        {
            if (content.Length > current.MaxAttachmentBytes)
            {
                return TooLarge(content.Length, current.MaxAttachmentBytes);
            }

            var author = book.Authors.FirstOrDefault()?.Author?.FullName;
            var title = MailAddresses.HeaderText(book.Title, 150);
            var text = ServerStrings.Format(lang, "mail.book", author is null ? title : $"{title} ({author})", s.Title);
            result = await mailer.SendAsync(new OutgoingMail(mail.Address, title, text,
                new MailFile(FileName(book, format, s.TitleAsFilename), MediaTypes.ForFormat(format), content)), ct);
        }

        if (!result.Sent)
        {
            return result.Failure == MailFailure.TooLarge
                ? TooLarge(result.Size ?? 0, result.Limit ?? 0)
                : mail with { State = BookMailState.Failed, Failure = result.Failure, At = DateTimeOffset.UtcNow };
        }

        log.LogInformation("Book {Book} sent to the e-reader of {User}", book.Id, user.UserName);
        try
        {
            await History.TouchAsync(db, user.Id, book.Id, ct);
        }
        catch (Exception ex)
        {
            // The mail is out, so this must not look like a failure and invite a second one.
            log.LogWarning(ex, "Book {Book} was sent, but not added to the history", book.Id);
        }

        return mail with { State = BookMailState.Sent, At = DateTimeOffset.UtcNow };
    }

    private async Task<(Stream? Content, MailFailure Failure)> OpenAsync(Book book, string format, CancellationToken ct)
    {
        try
        {
            if (format == book.Format)
            {
                return (BookStorage.Open(book.Library!, book), MailFailure.Missing);
            }

            var converted = await conversion.ConvertAsync(book.Library!, book, format, ct);
            return (converted is null ? null : File.OpenRead(converted.Path), MailFailure.Conversion);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            log.LogWarning(ex, "Book {Book} can't be read for sending", book.Id);
            return (null, format == book.Format ? MailFailure.Missing : MailFailure.Conversion);
        }
    }

    private BookMail Failed(Job job, MailFailure why) =>
        (Last(job.UserId, job.BookId) ?? new BookMail(job.BookId, "", "", BookMailState.Failed, DateTimeOffset.UtcNow))
        with { State = BookMailState.Failed, Failure = why, At = DateTimeOffset.UtcNow };

    /// <summary>
    /// The download name in plain ASCII letters: Kindle names PDFs after the file, and not every mail service reads encoded names.
    /// </summary>
    internal static string FileName(Book book, string format, bool byTitle)
    {
        var name = Path.GetFileNameWithoutExtension(DownloadNames.For(book, "x", byTitle));
        name = Unsafe().Replace(Translit.ToAscii(name), " ");
        name = Spaces().Replace(name, " ").Trim(' ', '.', '-');
        return (name.Any(char.IsLetterOrDigit) ? name : $"book {book.Id}") + "." + format;
    }

    [GeneratedRegex("[^A-Za-z0-9 .,()!&+-]")]
    private static partial Regex Unsafe();

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();

    private void Remember(Guid userId, BookMail mail) =>
        _mails.Set((userId, mail.BookId), mail, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1) });

    private bool TakeSlot(Guid userId)
    {
        var count = _counts.GetOrCreate(userId, e =>
        {
            e.Size = 1;
            e.AbsoluteExpirationRelativeToNow = Window;
            return new StrongBox<int>();
        })!;
        return ++count.Value <= MaxPerWindow;
    }
}

/// <summary>Two at a time, so one slow delivery doesn't hold up everybody.</summary>
internal sealed class BookMailWorker(BookMailer mailer) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => mailer.WorkAsync(stoppingToken), stoppingToken)));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The app stops. Without this the host logs it as a crash of the app.
        }
    }
}
