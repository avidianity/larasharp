using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class MailConfig
{
    internal static void Configure(ApplicationOptionsBuilder config)
    {
        config.Mail = config.Mail with
        {
            Mailer = config.Env("MAIL_MAILER", config.Mail.Mailer)!,
            From = config.Env("MAIL_FROM_ADDRESS", config.Mail.From),
            FromName = config.Env("MAIL_FROM_NAME", config.Mail.FromName),
        };
    }
}
