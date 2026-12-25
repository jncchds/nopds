using Microsoft.Extensions.DependencyInjection;
using Nopds.Infrastructure.Follows;

namespace Nopds.Mail;

public static class DependencyInjection
{
    public static IServiceCollection AddNopdsMail(this IServiceCollection services)
    {
        // The mail code sets its own times; no redirects, because requests carry secrets.
        services.AddHttpClient(GoogleMail.ClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        return services.AddSingleton<MailStore>()
            .AddSingleton(new GoogleEndpoints())
            .AddSingleton<GoogleMail>()
            .AddSingleton(new MailTimeouts())
            .AddSingleton<Mailer>()
            .AddSingleton<BookMailer>()
            .AddSingleton<INoticeChannel, MailNotices>()
            .AddSingleton<NoticeAddressLimits>()
            .AddScoped<NoticeAddresses>()
            .AddHostedService<BookMailWorker>();
    }
}
