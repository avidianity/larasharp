using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

public sealed record MailOptions(string Mailer)
{
    public string? From { get; init; }
    public SmtpOptions? Smtp { get; init; }
    public Secret? SendGridApiKey { get; init; }
}
