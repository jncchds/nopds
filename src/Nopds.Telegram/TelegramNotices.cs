using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Nopds.Infrastructure.Follows;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using L = Nopds.Infrastructure.Localization.ServerStrings;

namespace Nopds.Telegram;

/// <summary>Tells linked users about new books through the running bot.</summary>
public sealed class TelegramNotices(ILogger<TelegramNotices> log) : INoticeChannel
{
    /// <summary>With more, the message gets too long to read (Telegram's limit is 4096 characters).</summary>
    private const int MaxBooks = 10;

    /// <summary>The running bot; null while it is off or not connected.</summary>
    internal ITelegramBotClient? Bot { get; set; }

    public NoticeKind Kind => NoticeKind.Telegram;

    public bool Available => Bot is not null;

    public async Task<NoticeResult> SendAsync(Notice notice, CancellationToken ct)
    {
        if (Bot is not { } bot || notice.User.TelegramUserId is not { } chat)
        {
            return new NoticeResult(NoticeOutcome.Failed, TimeSpan.FromMinutes(1));
        }

        try
        {
            await bot.SendMessage(chat, Text(notice), parseMode: ParseMode.Html, replyMarkup: Keyboard(notice), cancellationToken: ct);
            return new NoticeResult(NoticeOutcome.Sent);
        }
        catch (ApiRequestException ex)
        {
            log.LogWarning("Telegram did not take a notice: {Code} {Message}", ex.ErrorCode, ex.Message);
            return ex.ErrorCode switch
            {
                // Blocked by the user, or the account is gone.
                403 => new NoticeResult(NoticeOutcome.Blocked),
                400 when ex.Message.Contains("chat not found", StringComparison.OrdinalIgnoreCase) => new NoticeResult(NoticeOutcome.Blocked),
                429 => new NoticeResult(NoticeOutcome.Failed, TimeSpan.FromSeconds(Math.Clamp(ex.Parameters?.RetryAfter ?? 60, 1, 86400))),
                400 => new NoticeResult(NoticeOutcome.Refused),
                _ => new NoticeResult(NoticeOutcome.Failed, TimeSpan.FromMinutes(5)),
            };
        }
        catch (RequestException ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Telegram can't be reached: {Error}", (ex.InnerException ?? ex).GetType().Name);
            return new NoticeResult(NoticeOutcome.Failed, TimeSpan.FromMinutes(5));
        }
    }

    internal static string Text(Notice notice)
    {
        var html = new StringBuilder("🔔 <b>").Append(Encode(L.Format(notice.Lang, "news.title", notice.Total), 200)).Append("</b>\n");
        foreach (var b in notice.Books.Take(MaxBooks))
        {
            html.Append("\n<b>").Append(Encode(b.Title, 120)).Append("</b>\n");
            var about = new List<string>();
            if (b.Authors.Count > 0)
            {
                about.Add(Encode(string.Join(", ", b.Authors.Take(3).Select(a => a.Name)), 100));
            }

            if (b.Series.FirstOrDefault() is { } s)
            {
                about.Add($"<i>{Encode(s.Number > 0 ? $"{BotUpdateHandler.Trim(s.Name, 60)} #{s.Number}" : s.Name, 80)}</i>");
            }

            if (about.Count > 0)
            {
                html.Append(string.Join(" · ", about)).Append('\n');
            }
        }

        if (notice.Total > MaxBooks)
        {
            html.Append('\n').Append(Encode(L.Format(notice.Lang, "news.more", notice.Total - MaxBooks), 200));
        }

        return html.ToString();
    }

    private static InlineKeyboardMarkup Keyboard(Notice notice)
    {
        var rows = notice.Books.Take(MaxBooks).Select(b =>
        {
            var author = b.Authors.FirstOrDefault()?.Name;
            return new[] { InlineKeyboardButton.WithCallbackData(BotUpdateHandler.Trim(author is null ? b.Title : $"{b.Title} — {author}", 60), $"b:{b.Id}") };
        }).ToList();
        if (notice.Total > MaxBooks)
        {
            rows.Add([InlineKeyboardButton.WithCallbackData(L.Get(notice.Lang, "tg.all"), "n:1")]);
        }

        return new InlineKeyboardMarkup(rows);
    }

    private static string Encode(string s, int max) => WebUtility.HtmlEncode(BotUpdateHandler.Trim(s, max));
}
