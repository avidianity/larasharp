using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

public sealed record MailOptions(string Mailer)
{
    public string? From { get; init; }
    public string? FromName { get; init; }
    public string? AlwaysTo { get; init; }
    public string? AlwaysReplyTo { get; init; }
    public SmtpOptions? Smtp { get; init; }
    public Secret? SendGridApiKey { get; init; }
    public IReadOnlyList<string> FailoverMailers { get; init; } = [];
    public IReadOnlyList<string> RoundRobinMailers { get; init; } = [];
}
