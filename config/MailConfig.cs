using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class MailConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        config.Mail = new MailOptions(
            Mailer: env.String("MAIL_MAILER", config.Mail.Mailer))
        {
            From = env.OptionalString("MAIL_FROM_ADDRESS", config.Mail.From),
            FromName = env.OptionalString("MAIL_FROM_NAME", config.Mail.FromName),
            AlwaysTo = env.OptionalString("MAIL_ALWAYS_TO", config.Mail.AlwaysTo),
            AlwaysReplyTo = env.OptionalString("MAIL_ALWAYS_REPLY_TO", config.Mail.AlwaysReplyTo),
            Smtp = config.Mail.Smtp,
            SendGridApiKey = env.OptionalSecret("SENDGRID_API_KEY", config.Mail.SendGridApiKey),
            FailoverMailers = env.List("MAIL_FAILOVER_MAILERS", config.Mail.FailoverMailers),
            RoundRobinMailers = env.List("MAIL_ROUNDROBIN_MAILERS", config.Mail.RoundRobinMailers),
        };
    }
}
