using Larasharp.Framework.Configuration;
using Larasharp.Framework.Mail;

namespace Larasharp.App.Config;

internal static class MailConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<MailSettings>((mail, env) => mail with
        {
            Mailer = env.String("MAIL_MAILER", mail.Mailer),
            From = env.OptionalString("MAIL_FROM_ADDRESS", mail.From),
            FromName = env.OptionalString("MAIL_FROM_NAME", mail.FromName),
        });
}
