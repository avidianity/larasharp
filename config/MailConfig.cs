using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class MailConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        var smtpHost = env.OptionalString("MAIL_HOST");
        var smtp = smtpHost is not null
            ? new SmtpOptions(
                Host: smtpHost,
                Port: env.Int("MAIL_PORT", 587),
                StartTls: env.Bool("MAIL_STARTTLS", true),
                Username: env.OptionalString("MAIL_USERNAME"),
                Password: env.OptionalSecret("MAIL_PASSWORD"))
            : config.Mail.Smtp;

        config.Mail = new MailOptions(
            Mailer: env.String("MAIL_MAILER", config.Mail.Mailer))
        {
            From = env.OptionalString("MAIL_FROM_ADDRESS") ?? config.Mail.From,
            FromName = env.OptionalString("MAIL_FROM_NAME") ?? config.Mail.FromName,
            AlwaysTo = env.OptionalString("MAIL_ALWAYS_TO") ?? config.Mail.AlwaysTo,
            AlwaysReplyTo = env.OptionalString("MAIL_ALWAYS_REPLY_TO") ?? config.Mail.AlwaysReplyTo,
            Smtp = smtp,
            SendGridApiKey = env.OptionalSecret("SENDGRID_API_KEY") ?? config.Mail.SendGridApiKey,
            FailoverMailers = env.List("MAIL_FAILOVER_MAILERS"),
            RoundRobinMailers = env.List("MAIL_ROUNDROBIN_MAILERS"),
        };
    }
}
