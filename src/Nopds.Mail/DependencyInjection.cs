using Microsoft.Extensions.DependencyInjection;

namespace Nopds.Mail;

public static class DependencyInjection
{
    public static IServiceCollection AddNopdsMail(this IServiceCollection services) =>
        services.AddSingleton<MailStore>()
            .AddSingleton(new MailTimeouts())
            .AddSingleton<Mailer>()
            .AddSingleton<BookMailer>()
            .AddHostedService<BookMailWorker>();
}
