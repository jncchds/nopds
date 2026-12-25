using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nopds.Conversion;
using Nopds.Domain.Entities;
using Nopds.Domain.Text;
using Nopds.Formats;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Data;
using Nopds.Infrastructure.Follows;
using Nopds.Infrastructure.Identity;
using Nopds.Infrastructure.Reading;
using Nopds.Infrastructure.Settings;
using Nopds.Infrastructure.Uploads;
using Nopds.Mail;
using Nopds.Scanner;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using L = Nopds.Infrastructure.Localization.ServerStrings;

namespace Nopds.Telegram;

/// <summary>
/// Bot conversation (ported from SimpleOPDS sopds_telebot): free-text search with a choice of books,
/// authors or series, paged inline keyboards, book cards and file delivery (original or converted). Linked users may
/// also send book files, which go into the upload library through the same <see cref="BookUploader"/> as web uploads.
/// Callback data stays under Telegram's 64-byte limit by keeping search terms in a short-lived cache.
/// </summary>
internal sealed class BotUpdateHandler(IServiceScopeFactory scopes, SettingsStore settings, TelegramLinks links, ILogger<BotUpdateHandler> log) : IUpdateHandler
{
    private const long MaxTelegramFile = 50L * 1024 * 1024;

    /// <summary>Bots may download files of at most 20 MB from the Telegram Bot API.</summary>
    private const long MaxTelegramDownload = 20L * 1024 * 1024;

    private const int UploadsPerWindow = 30;
    private static readonly TimeSpan UploadWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan UploadTimeout = TimeSpan.FromMinutes(2);
    private static readonly MemoryCache Queries = new(new MemoryCacheOptions { SizeLimit = 10_000 });
    private static readonly MemoryCache UploadCounts = new(new MemoryCacheOptions { SizeLimit = 10_000 });

    private sealed record Caller(AppUser? User, Scope Scope, string Lang);

    public async Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
    {
        try
        {
            if (update.Message is { Text: { } text } message && message.From is { } from)
            {
                await OnMessageAsync(bot, message.Chat.Id, from, text.Trim(), ct);
            }
            else if (update.Message is { Document: { } document } docMessage && docMessage.From is { } sender && docMessage.Chat.Type == ChatType.Private)
            {
                await OnDocumentAsync(bot, docMessage.Chat.Id, sender, document, ct);
            }
            else if (update.CallbackQuery is { Data: { } data, Message: { } cbMessage } cb)
            {
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                await OnCallbackAsync(bot, cbMessage.Chat.Id, cbMessage, cb.From, data, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Telegram update failed");
        }
    }

    public Task HandleErrorAsync(ITelegramBotClient bot, Exception exception, HandleErrorSource source, CancellationToken ct)
    {
        log.LogWarning(exception, "Telegram polling error ({Source})", source);
        return Task.CompletedTask;
    }

    private async Task<Caller?> IdentifyAsync(IServiceProvider sp, User from, CancellationToken ct)
    {
        var db = sp.GetRequiredService<NopdsDbContext>();
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.TelegramUserId == from.Id, ct);
        if (user is null && !string.IsNullOrEmpty(from.Username))
        {
            // Links made by typing a username before deep links existed: adopt the id on first contact.
            var name = from.Username.ToLowerInvariant();
            user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.TelegramUserId == null && u.TelegramUsername != null && u.TelegramUsername.ToLower() == name, ct);
            if (user is not null)
            {
                await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(x => x.SetProperty(u => u.TelegramUserId, from.Id), ct);
            }
        }
        else if (user is not null && user.TelegramUsername != from.Username)
        {
            await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(x => x.SetProperty(u => u.TelegramUsername, from.Username), ct);
        }

        var s = settings.Current;
        if (user is null && s.Telegram.RequireLinkedUser)
        {
            return null;
        }

        if (user is not null && !user.CanSignIn(DateTimeOffset.UtcNow))
        {
            return null;
        }

        var lang = UiLanguages.Match(user?.UiLanguage) ?? UiLanguages.Match(from.LanguageCode) ?? UiLanguages.Default;
        var isAdmin = user?.IsAdmin == true;
        var allowed = isAdmin ? null : sp.GetRequiredService<UploadLibrary>().Extend(user?.AllowedLibraryIds);
        var scope = new Scope(allowed, null, user?.HideDuplicates ?? s.HideDuplicates, s.PreferredFormats, lang, user?.Id, isAdmin);
        return new Caller(user, scope, lang);
    }

    private async Task OnMessageAsync(ITelegramBotClient bot, long chat, User from, string text, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (command, rest) = SplitCommand(text);
        if (command == "/start" && rest.Length > 0)
        {
            await LinkAsync(bot, chat, scope.ServiceProvider, from, rest, ct);
            return;
        }

        var caller = await IdentifyAsync(scope.ServiceProvider, from, ct);
        var lang = caller?.Lang ?? UiLanguages.Match(from.LanguageCode) ?? UiLanguages.Default;
        if (caller is null)
        {
            await bot.SendMessage(chat, L.Get(lang, "tg.denied"), cancellationToken: ct);
            return;
        }

        switch (command)
        {
            case "/start":
            case "/help":
                await bot.SendMessage(chat, Welcome(scope.ServiceProvider, caller), cancellationToken: ct);
                return;
            case "/books":
            case "/authors":
            case "/series":
                if (rest.Length > 0)
                {
                    await SearchAsync(bot, chat, scope.ServiceProvider, caller, command[1], Remember(rest), 1, ct);
                }

                return;
        }

        if (text.StartsWith('/') || text.Length == 0)
        {
            await bot.SendMessage(chat, Welcome(scope.ServiceProvider, caller), cancellationToken: ct);
            return;
        }

        var qid = Remember(text);
        var keyboard = new InlineKeyboardMarkup([
            [
                InlineKeyboardButton.WithCallbackData(L.Get(lang, "tg.books"), $"q:b:{qid}:1"),
                InlineKeyboardButton.WithCallbackData(L.Get(lang, "tg.authors"), $"q:a:{qid}:1"),
                InlineKeyboardButton.WithCallbackData(L.Get(lang, "tg.series"), $"q:s:{qid}:1"),
            ],
        ]);
        await bot.SendMessage(chat, L.Format(lang, "tg.choose", text), replyMarkup: keyboard, cancellationToken: ct);
    }

    private static string Welcome(IServiceProvider sp, Caller caller)
    {
        var text = L.Get(caller.Lang, "tg.welcome");
        return caller.User is not null && sp.GetRequiredService<UploadLibrary>().Enabled ? text + "\n\n" + L.Get(caller.Lang, "tg.uploadHelp") : text;
    }

    /// <summary>
    /// A book file sent to the bot: only linked accounts that may sign in, with uploads on, within a per-user rate limit.
    /// Type and size are checked before anything is downloaded; the download is capped and lands in a temporary file.
    /// </summary>
    private async Task OnDocumentAsync(ITelegramBotClient bot, long chat, User from, Document document, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var caller = await IdentifyAsync(sp, from, ct);
        var lang = caller?.Lang ?? UiLanguages.Match(from.LanguageCode) ?? UiLanguages.Default;
        if (caller is null)
        {
            await bot.SendMessage(chat, L.Get(lang, "tg.denied"), cancellationToken: ct);
            return;
        }

        if (caller.User is not { } user)
        {
            await bot.SendMessage(chat, L.Get(lang, "tg.uploadNeedsAccount"), cancellationToken: ct);
            return;
        }

        var uploader = sp.GetRequiredService<BookUploader>();
        if (!uploader.Enabled)
        {
            await bot.SendMessage(chat, L.Get(lang, "tg.uploadOff"), cancellationToken: ct);
            return;
        }

        if (!TakeUploadSlot(user.Id))
        {
            await bot.SendMessage(chat, L.Get(lang, "tg.uploadBusy"), cancellationToken: ct);
            return;
        }

        var name = document.FileName ?? string.Empty;
        var limit = Math.Min(uploader.MaxBytes, MaxTelegramDownload);
        try
        {
            await uploader.CheckAsync(name, document.FileSize, ct);
            if (document.FileSize > limit)
            {
                throw new UploadRejectedException(UploadRejection.TooLarge, name);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(UploadTimeout);
            var upload = await uploader.SaveAsync(name, (stream, c) => bot.GetInfoAndDownloadFile(document.FileId, stream, c),
                user.Id, user.UserName, false, "telegram", timeout.Token);
            uploader.Commit([upload]);
            await bot.SendMessage(chat, UploadText(lang, upload.OriginalName, upload.IsPrivate), replyMarkup: PrivacyKeyboard(lang, upload.Id, upload.IsPrivate),
                cancellationToken: ct);
        }
        catch (UploadRejectedException ex)
        {
            var display = Trim(ex.FileName.Length > 0 ? ex.FileName : "?", 80);
            var message = ex.Code switch
            {
                UploadRejection.Empty => L.Format(lang, "tg.uploadEmpty", display),
                UploadRejection.TooLarge => L.Format(lang, "tg.uploadTooLarge", display, limit / (1024 * 1024)),
                _ => L.Format(lang, "tg.uploadUnsupported", display, string.Join(", ", await uploader.AcceptedExtensionsAsync(ct))),
            };
            await bot.SendMessage(chat, message, cancellationToken: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Telegram upload of {File} by {User} failed", name, user.UserName);
            await bot.SendMessage(chat, L.Get(lang, "tg.error"), cancellationToken: ct);
        }
    }

    /// <summary>Uploader or admin flips who sees an uploaded book, like the privacy toggle on the web upload page.</summary>
    private async Task SetPrivacyAsync(ITelegramBotClient bot, long chat, int messageId, IServiceProvider sp, Caller caller, long uploadId, bool isPrivate,
        CancellationToken ct)
    {
        var db = sp.GetRequiredService<NopdsDbContext>();
        var upload = caller.User is null ? null : await db.Uploads.FirstOrDefaultAsync(u => u.Id == uploadId, ct);
        if (upload is null || (!caller.Scope.IsAdmin && upload.UserId != caller.User!.Id))
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, "nothing"), cancellationToken: ct);
            return;
        }

        upload.IsPrivate = isPrivate;
        await db.SaveChangesAsync(ct);
        StatsInvalidation.Invalidate();
        await bot.EditMessageText(chat, messageId, UploadText(caller.Lang, upload.OriginalName, isPrivate), replyMarkup: PrivacyKeyboard(caller.Lang, upload.Id, isPrivate),
            cancellationToken: ct);
    }

    private static string UploadText(string lang, string name, bool isPrivate) =>
        L.Format(lang, isPrivate ? "tg.uploadedPrivate" : "tg.uploadedPublic", Trim(name, 80));

    private static InlineKeyboardMarkup PrivacyKeyboard(string lang, long uploadId, bool isPrivate) =>
        new([[InlineKeyboardButton.WithCallbackData(L.Get(lang, isPrivate ? "tg.makePublic" : "tg.makePrivate"), $"u:{uploadId}:{(isPrivate ? 0 : 1)}")]]);

    /// <summary>Counts a file against the user's upload allowance for the current window.</summary>
    private static bool TakeUploadSlot(Guid userId)
    {
        lock (UploadCounts)
        {
            var count = UploadCounts.GetOrCreate(userId, e =>
            {
                e.Size = 1;
                e.AbsoluteExpirationRelativeToNow = UploadWindow;
                return new StrongBox<int>();
            })!;
            return ++count.Value <= UploadsPerWindow;
        }
    }

    private async Task LinkAsync(ITelegramBotClient bot, long chat, IServiceProvider sp, User from, string token, CancellationToken ct)
    {
        var db = sp.GetRequiredService<NopdsDbContext>();
        var userId = links.Consume(token);
        var user = userId is null ? null : await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        var lang = UiLanguages.Match(user?.UiLanguage) ?? UiLanguages.Match(from.LanguageCode) ?? UiLanguages.Default;
        if (user is null)
        {
            await bot.SendMessage(chat, L.Get(lang, "tg.linkExpired"), cancellationToken: ct);
            return;
        }

        // One Telegram account belongs to one web user: move it if it was linked elsewhere.
        await db.Users.Where(u => u.TelegramUserId == from.Id && u.Id != user.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(u => u.TelegramUserId, (long?)null).SetProperty(u => u.TelegramUsername, (string?)null), ct);
        user.TelegramUserId = from.Id;
        user.TelegramUsername = from.Username;
        await db.SaveChangesAsync(ct);
        await bot.SendMessage(chat, L.Format(lang, "tg.linked", user.UserName ?? string.Empty) + "\n\n" + L.Get(lang, "tg.welcome"), cancellationToken: ct);
    }

    private async Task OnCallbackAsync(ITelegramBotClient bot, long chat, Message message, User from, string data, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var caller = await IdentifyAsync(sp, from, ct);
        if (caller is null)
        {
            await bot.SendMessage(chat, L.Get(UiLanguages.Match(from.LanguageCode) ?? "en", "tg.denied"), cancellationToken: ct);
            return;
        }

        var p = data.Split(':');
        switch (p[0])
        {
            case "q" when p.Length == 4:
                await SearchAsync(bot, chat, sp, caller, p[1][0], p[2], int.Parse(p[3]), ct);
                break;
            case "a" when p.Length == 3:
                await BooksAsync(bot, chat, sp, caller, new BookQuery { AuthorId = long.Parse(p[1]) }, $"a:{p[1]}", int.Parse(p[2]), ct);
                break;
            case "s" when p.Length == 3:
                await BooksAsync(bot, chat, sp, caller, new BookQuery { SeriesId = long.Parse(p[1]), Sort = BookSort.SeriesNumber }, $"s:{p[1]}", int.Parse(p[2]), ct);
                break;
            case "b" when p.Length == 2:
                await BookCardAsync(bot, chat, sp, caller, long.Parse(p[1]), ct);
                break;
            case "w" when p.Length == 3:
                await SetWantAsync(bot, chat, message.Id, sp, caller, long.Parse(p[1]), p[2] == "1", ct);
                break;
            case "f" when p.Length == 4:
                await SetFollowAsync(bot, chat, message, sp, caller, p[1] == "a" ? FollowKind.Author : FollowKind.Series, long.Parse(p[2]), p[3] == "1", ct);
                break;
            case "n" when p.Length == 2 && caller.User is not null:
                await BooksAsync(bot, chat, sp, caller, new BookQuery { News = true, Sort = BookSort.Shelf }, "n", int.Parse(p[1]), ct);
                break;
            case "d" when p.Length == 3:
                await SendBookAsync(bot, chat, sp, caller, long.Parse(p[1]), p[2], ct);
                break;
            case "e" when p.Length == 2:
                await SendToEReaderAsync(bot, chat, sp, caller, long.Parse(p[1]), ct);
                break;
            case "u" when p.Length == 3:
                await SetPrivacyAsync(bot, chat, message.Id, sp, caller, long.Parse(p[1]), p[2] == "1", ct);
                break;
        }
    }

    private async Task SearchAsync(ITelegramBotClient bot, long chat, IServiceProvider sp, Caller caller, char kind, string qid, int page, CancellationToken ct)
    {
        if (!Queries.TryGetValue(qid, out string? text) || text is null)
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, "tg.welcome"), cancellationToken: ct);
            return;
        }

        var catalog = sp.GetRequiredService<CatalogService>();
        var size = settings.Current.Telegram.MaxItems;
        if (kind == 'b')
        {
            await BooksAsync(bot, chat, sp, caller, new BookQuery { Text = text, Match = TextMatch.Contains }, $"q:b:{qid}", page, ct);
            return;
        }

        var query = new NameQuery { Text = text, Match = TextMatch.Contains, Page = page, PageSize = size };
        var result = kind == 'a' ? await catalog.AuthorsAsync(caller.Scope, query, ct) : await catalog.SeriesAsync(caller.Scope, query, ct);
        if (result.Items.Count == 0)
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, "nothing"), cancellationToken: ct);
            return;
        }

        var rows = result.Items
            .Select(i => new[] { InlineKeyboardButton.WithCallbackData($"{Trim(i.Name, 50)} ({i.Books})", $"{(kind == 'a' ? 'a' : 's')}:{i.Id}:1") })
            .ToList();
        if (result.HasNext)
        {
            rows.Add([InlineKeyboardButton.WithCallbackData(L.Get(caller.Lang, "tg.more"), $"q:{kind}:{qid}:{page + 1}")]);
        }

        var title = L.Get(caller.Lang, (result.Similar ? "similar." : "found.") + (kind == 'a' ? "authors" : "series"));
        await bot.SendMessage(chat, $"{title}: {text}", replyMarkup: new InlineKeyboardMarkup(rows), cancellationToken: ct);
    }

    private async Task BooksAsync(ITelegramBotClient bot, long chat, IServiceProvider sp, Caller caller, BookQuery query, string pagePrefix, int page, CancellationToken ct)
    {
        var catalog = sp.GetRequiredService<CatalogService>();
        var size = settings.Current.Telegram.MaxItems;
        var result = await catalog.BooksAsync(caller.Scope, query with { Page = page, PageSize = size }, ct);
        if (result.Items.Count == 0)
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, "nothing"), cancellationToken: ct);
            return;
        }

        var rows = result.Items.Select(b =>
        {
            var author = b.Authors.FirstOrDefault()?.Name;
            var label = author is null ? b.Title : $"{b.Title} — {author}";
            return new[] { InlineKeyboardButton.WithCallbackData($"{Trim(label, 60)} [{b.Format}]", $"b:{b.Id}") };
        }).ToList();
        if (result.HasNext)
        {
            rows.Add([InlineKeyboardButton.WithCallbackData(L.Get(caller.Lang, "tg.more"), $"{pagePrefix}:{page + 1}")]);
        }

        if (caller.User is { } user && (query.AuthorId ?? query.SeriesId) is { } target)
        {
            var kind = query.AuthorId is null ? FollowKind.Series : FollowKind.Author;
            rows.Add([FollowButton(caller.Lang, kind, target, await sp.GetRequiredService<FollowService>().FindAsync(user.Id, kind, target, ct) is not null)]);
        }

        await bot.SendMessage(chat, L.Get(caller.Lang, result.Similar ? "similar.books" : "found.books"), replyMarkup: new InlineKeyboardMarkup(rows), cancellationToken: ct);
    }

    private async Task BookCardAsync(ITelegramBotClient bot, long chat, IServiceProvider sp, Caller caller, long id, CancellationToken ct)
    {
        var catalog = sp.GetRequiredService<CatalogService>();
        var conversion = sp.GetRequiredService<ConversionService>();
        var b = await catalog.BookAsync(caller.Scope, id, ct);
        if (b is null)
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, "nothing"), cancellationToken: ct);
            return;
        }

        var html = new StringBuilder();
        html.Append("<b>").Append(WebUtility.HtmlEncode(b.Title)).Append("</b>\n");
        if (b.Authors.Count > 0)
        {
            html.Append(WebUtility.HtmlEncode(string.Join(", ", b.Authors.Select(a => a.Name)))).Append('\n');
        }

        foreach (var s in b.Series)
        {
            html.Append("<i>").Append(WebUtility.HtmlEncode(s.Number > 0 ? $"{s.Name} #{s.Number}" : s.Name)).Append("</i>\n");
        }

        if (b.Genres.Count > 0)
        {
            html.Append(WebUtility.HtmlEncode(string.Join(", ", b.Genres.Select(g => g.Name)))).Append('\n');
        }

        html.Append($"{b.Format.ToUpperInvariant()} · {Math.Max(1, b.FileSize / 1024)} KB");
        if (!string.IsNullOrEmpty(b.Annotation))
        {
            html.Append("\n\n").Append(WebUtility.HtmlEncode(Trim(b.Annotation, 700)));
        }

        await bot.SendMessage(chat, html.ToString(), parseMode: ParseMode.Html, replyMarkup: CardKeyboard(caller, b, conversion, sp.GetRequiredService<BookMailer>()), cancellationToken: ct);
    }

    private static InlineKeyboardMarkup CardKeyboard(Caller caller, BookSummary b, ConversionService conversion, BookMailer mailer)
    {
        var buttons = new List<InlineKeyboardButton> { InlineKeyboardButton.WithCallbackData($"⬇ {b.Format.ToUpperInvariant()}", $"d:{b.Id}:-") };
        buttons.AddRange(conversion.TargetsFor(b.Format).Select(f => InlineKeyboardButton.WithCallbackData($"⬇ {f.ToUpperInvariant()}", $"d:{b.Id}:{f}")));
        var rows = new List<InlineKeyboardButton[]> { buttons.ToArray() };
        if (caller.User is not null && mailer.FormatFor(b.Format) is not null)
        {
            rows.Add([InlineKeyboardButton.WithCallbackData(L.Get(caller.Lang, "tg.send"), $"e:{b.Id}")]);
        }

        if (caller.User is not null)
        {
            var wanted = b.Reading?.Status == ReadingStatus.WantToRead;
            rows.Add([InlineKeyboardButton.WithCallbackData(L.Get(caller.Lang, wanted ? "tg.unwant" : "tg.want"), $"w:{b.Id}:{(wanted ? 0 : 1)}")]);
        }

        foreach (var a in b.Authors.Take(2))
        {
            rows.Add([InlineKeyboardButton.WithCallbackData($"👤 {Trim(a.Name, 40)}", $"a:{a.Id}:1")]);
        }

        foreach (var s in b.Series.Take(2))
        {
            rows.Add([InlineKeyboardButton.WithCallbackData($"📚 {Trim(s.Name, 40)}", $"s:{s.Id}:1")]);
        }

        return new InlineKeyboardMarkup(rows);
    }

    /// <summary>Puts the book on the user's "want to read" list or takes it off, and shows that on the card's button.</summary>
    private async Task SetWantAsync(ITelegramBotClient bot, long chat, int messageId, IServiceProvider sp, Caller caller, long id, bool want, CancellationToken ct)
    {
        var catalog = sp.GetRequiredService<CatalogService>();
        if (caller.User is not { } user || !await catalog.CanSeeBookAsync(caller.Scope, id, ct))
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, "nothing"), cancellationToken: ct);
            return;
        }

        var shelves = sp.GetRequiredService<UserShelves>();
        await (want ? shelves.SetStatusAsync(user.Id, id, ReadingStatus.WantToRead, ct) : shelves.UnplanAsync(user.Id, id, ct));
        if (await catalog.BookAsync(caller.Scope, id, ct) is { } book)
        {
            await bot.EditMessageReplyMarkup(chat, messageId, CardKeyboard(caller, book, sp.GetRequiredService<ConversionService>(), sp.GetRequiredService<BookMailer>()), cancellationToken: ct);
        }
    }

    private static InlineKeyboardButton FollowButton(string lang, FollowKind kind, long target, bool following) => InlineKeyboardButton.WithCallbackData(
        L.Get(lang, following ? "tg.unfollow" : kind == FollowKind.Author ? "tg.followAuthor" : "tg.followSeries"),
        $"f:{(kind == FollowKind.Author ? 'a' : 's')}:{target}:{(following ? 0 : 1)}");

    /// <summary>Follows the author or series whose books are listed, or stops, and shows that on the button below the list.</summary>
    private async Task SetFollowAsync(ITelegramBotClient bot, long chat, Message message, IServiceProvider sp, Caller caller, FollowKind kind, long target, bool follow,
        CancellationToken ct)
    {
        var follows = sp.GetRequiredService<FollowService>();
        var result = FollowResult.NotFound;
        if (caller.User is { } user)
        {
            if (follow)
            {
                (result, _) = await follows.FollowAsync(caller.Scope, kind, target, ct);
            }
            else
            {
                result = FollowResult.Ok;
                if (await follows.FindAsync(user.Id, kind, target, ct) is { } id)
                {
                    await follows.UnfollowAsync(user.Id, id, ct);
                }
            }
        }

        if (result != FollowResult.Ok)
        {
            await bot.SendMessage(chat, result == FollowResult.TooMany ? L.Format(caller.Lang, "tg.followTooMany", Follow.MaxPerUser) : L.Get(caller.Lang, "nothing"), cancellationToken: ct);
            return;
        }

        if (message.ReplyMarkup is not { } markup)
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, follow ? "tg.followed" : "tg.unfollowed"), cancellationToken: ct);
            return;
        }

        // The other buttons stay, whatever page they show.
        var rows = markup.InlineKeyboard.Select(row => row.Select(b => b.CallbackData?.StartsWith("f:", StringComparison.Ordinal) == true
            ? FollowButton(caller.Lang, kind, target, follow) : b).ToArray()).ToArray();
        await bot.EditMessageReplyMarkup(chat, message.Id, new InlineKeyboardMarkup(rows), cancellationToken: ct);
        if (follow && await NeedsHintAsync(sp, caller.User!.Id, ct))
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, "tg.followed"), cancellationToken: ct);
        }
    }

    /// <summary>Following alone sends nothing; whoever has not switched notices on is told where to do that.</summary>
    private static async Task<bool> NeedsHintAsync(IServiceProvider sp, Guid userId, CancellationToken ct) =>
        !await sp.GetRequiredService<NopdsDbContext>().NoticeSettings.AnyAsync(s => s.UserId == userId && s.Telegram, ct);

    private async Task SendBookAsync(ITelegramBotClient bot, long chat, IServiceProvider sp, Caller caller, long id, string format, CancellationToken ct)
    {
        var catalog = sp.GetRequiredService<CatalogService>();
        var book = await catalog.BookEntityAsync(caller.Scope, id, ct);
        if (book?.Library is null)
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, "nothing"), cancellationToken: ct);
            return;
        }

        var target = format == "-" ? book.Format : format;
        Stream? stream;
        if (target == book.Format)
        {
            stream = BookStorage.Open(book.Library, book);
        }
        else
        {
            var converted = await sp.GetRequiredService<ConversionService>().ConvertAsync(book.Library, book, target, ct);
            stream = converted is null ? null : File.OpenRead(converted.Path);
        }

        if (stream is null)
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, "tg.error"), cancellationToken: ct);
            return;
        }

        await using (stream)
        {
            if (stream.CanSeek && stream.Length > MaxTelegramFile)
            {
                await bot.SendMessage(chat, L.Get(caller.Lang, "tg.toolarge"), cancellationToken: ct);
                return;
            }

            var name = Translit.ToAscii(Trim(book.Title, 80)) + "." + target;
            await bot.SendDocument(chat, InputFile.FromStream(stream, name), caption: book.Title, cancellationToken: ct);
        }

        if (caller.User is { } user)
        {
            await History.TouchAsync(sp.GetRequiredService<NopdsDbContext>(), user.Id, id, ct);
        }
    }

    /// <summary>Mails the book to the user's e-reader. The mail server may be slow, so the outcome comes as a second message.</summary>
    private async Task SendToEReaderAsync(ITelegramBotClient bot, long chat, IServiceProvider sp, Caller caller, long id, CancellationToken ct)
    {
        var book = caller.User is null ? null : await sp.GetRequiredService<CatalogService>().BookAsync(caller.Scope, id, ct);
        if (book is null)
        {
            await bot.SendMessage(chat, L.Get(caller.Lang, "nothing"), cancellationToken: ct);
            return;
        }

        var (mail, done) = sp.GetRequiredService<BookMailer>().Send(caller.User!.Id, caller.User.EReaderAddress, id, book.Format, book.FileSize);
        await bot.SendMessage(chat, MailText(caller.Lang, book.Title, mail), cancellationToken: ct);
        if (done is not null)
        {
            _ = ReportAsync();
        }

        async Task ReportAsync()
        {
            try
            {
                await bot.SendMessage(chat, MailText(caller.Lang, book.Title, await done.WaitAsync(ct)), cancellationToken: ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Telegram message about a sent book failed");
            }
            catch (OperationCanceledException)
            {
                // The bot stops.
            }
        }
    }

    private static string MailText(string lang, string title, BookMail mail)
    {
        title = Trim(title, 80);
        return mail switch
        {
            { State: BookMailState.Sent } => L.Format(lang, "tg.sent", title, mail.Address),
            { State: BookMailState.Queued or BookMailState.Sending } => L.Format(lang, "tg.sendQueued", title, mail.Address),
            { Failure: MailFailure.NoAddress } => L.Get(lang, "tg.sendNoAddress"),
            { Failure: MailFailure.TooLarge } => L.Format(lang, "tg.sendTooLarge", title, Megabytes(mail.Size), Megabytes(mail.Limit)),
            { Failure: MailFailure.TooMany or MailFailure.Busy } => L.Get(lang, "tg.sendTooMany"),
            { Failure: MailFailure.Off or MailFailure.Unsupported or MailFailure.Missing or MailFailure.Conversion } => L.Get(lang, "tg.sendUnavailable"),
            _ => L.Format(lang, "tg.sendFailed", title),
        };

        static string Megabytes(long? bytes) => ((bytes ?? 0) / 1024.0 / 1024).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static (string Command, string Args) SplitCommand(string text)
    {
        if (!text.StartsWith('/'))
        {
            return (string.Empty, text);
        }

        var space = text.IndexOf(' ');
        var cmd = (space < 0 ? text : text[..space]).Split('@')[0].ToLowerInvariant();
        return (cmd, space < 0 ? string.Empty : text[(space + 1)..].Trim());
    }

    private static string Remember(string text)
    {
        var id = Guid.NewGuid().ToString("N")[..10];
        Queries.Set(id, text, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = TimeSpan.FromHours(6) });
        return id;
    }

    /// <summary>Never cuts a character of two code units in half.</summary>
    internal static string Trim(string s, int max) => s.Length <= max ? s : s[..(char.IsHighSurrogate(s[max - 2]) ? max - 2 : max - 1)] + "…";
}
