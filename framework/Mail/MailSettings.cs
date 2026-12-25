using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Support;
using System.Net.Mail;

namespace Larasharp.Framework.Mail;

/// <summary>The settings of outgoing email.</summary>
public sealed record MailSettings(string Mailer) : ISettings<MailSettings>
{
    /// <inheritdoc />
    public static string Section => "mail";

    public string? From { get; init; }
    public string? FromName { get; init; }
    public string? AlwaysTo { get; init; }
    public string? AlwaysReplyTo { get; init; }
    public SmtpOptions? Smtp { get; init; }
    public Secret? SendGridApiKey { get; init; }
    public IReadOnlyList<string> FailoverMailers { get; init; } = [];
    public IReadOnlyList<string> RoundRobinMailers { get; init; } = [];

    /// <inheritdoc />
    public static MailSettings Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var mailer = env.Required("MAIL_MAILER");
        var failover = ReadPool(env, "MAIL_FAILOVER_MAILERS", mailer, "failover");
        var roundRobin = ReadPool(env, "MAIL_ROUNDROBIN_MAILERS", mailer, "roundrobin");
        if (failover.Contains("roundrobin", StringComparer.Ordinal) && roundRobin.Contains("failover", StringComparer.Ordinal))
            throw SettingsError.Of("MAIL_FAILOVER_MAILERS", "and MAIL_ROUNDROBIN_MAILERS must not contain each other.");
        string[] used = [mailer, .. failover, .. roundRobin];
        var usesSmtp = used.Contains("smtp", StringComparer.Ordinal) || env.Has("MAIL_HOST");
        var usesSendGrid = used.Contains("sendgrid", StringComparer.Ordinal) || env.Has("SENDGRID_API_KEY");
        if (usesSmtp || usesSendGrid)
            _ = env.Required("MAIL_FROM_ADDRESS");
        return new(mailer)
        {
            From = ReadAddress(env, "MAIL_FROM_ADDRESS"),
            FromName = ReadLine(env, "MAIL_FROM_NAME"),
            AlwaysTo = ReadAddress(env, "MAIL_ALWAYS_TO"),
            AlwaysReplyTo = ReadAddress(env, "MAIL_ALWAYS_REPLY_TO"),
            Smtp = usesSmtp ? ReadSmtp(env) : null,
            SendGridApiKey = usesSendGrid ? env.RequiredSecret("SENDGRID_API_KEY") : null,
            FailoverMailers = failover,
            RoundRobinMailers = roundRobin,
        };
    }

    /// <summary>Checks that every selected mailer is registered.</summary>
    public void Check(IServiceProvider services)
    {
        services.CheckDriver<IMailTransport>("MAIL_MAILER", Mailer);
        if (Mailer == "failover")
            CheckPool(services, "MAIL_FAILOVER_MAILERS", FailoverMailers);
        if (Mailer == "roundrobin")
            CheckPool(services, "MAIL_ROUNDROBIN_MAILERS", RoundRobinMailers);
    }

    private static void CheckPool(IServiceProvider services, string setting, IReadOnlyList<string> mailers)
    {
        foreach (var mailer in mailers)
            services.CheckDriver<IMailTransport>(setting, mailer);
    }

    private static IReadOnlyList<string> ReadPool(Env env, string key, string mailer, string pool)
    {
        if (mailer != pool && !env.Has(key))
            return [];
        _ = env.Required(key);
        var names = env.List(key);
        if (names.Count == 0 || !names.All(IsMailerName))
            throw SettingsError.Of(key, "must be a list of mailer names, separated by commas.");
        if (names.Contains(pool, StringComparer.Ordinal))
            throw SettingsError.Of(key, $"must not contain '{pool}'.");
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count)
            throw SettingsError.Of(key, "must not contain a mailer twice.");
        return names;
    }

    private static bool IsMailerName(string name) =>
        name.All(static character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static string? ReadAddress(Env env, string key)
    {
        var value = ReadLine(env, key);
        if (value is null || (MailAddress.TryCreate(value, out var address) && address.Address == value))
            return value;
        throw SettingsError.Of(key, "must be an email address without a name.");
    }

    private static string? ReadLine(Env env, string key)
    {
        var value = env.OptionalString(key);
        return value is null || value.AsSpan().IndexOfAny('\r', '\n') < 0
            ? value
            : throw SettingsError.Of(key, "must not contain a line break.");
    }

    private static SmtpOptions ReadSmtp(Env env)
    {
        var host = env.Required("MAIL_HOST");
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw SettingsError.Of("MAIL_HOST", "must be a host name or an IP address.");
        var port = env.Int("MAIL_PORT", 587);
        if (port is < 1 or > 65535)
            throw SettingsError.Of("MAIL_PORT", "must be between 1 and 65535.");
        var hasLogin = env.Has("MAIL_USERNAME") || env.Has("MAIL_PASSWORD");
        var startTls = ReadStartTls(env, hasLogin);
        return hasLogin
            ? new(host, port, startTls, env.Required("MAIL_USERNAME"), env.RequiredSecret("MAIL_PASSWORD"))
            : new(host, port, startTls);
    }

    private static bool ReadStartTls(Env env, bool hasLogin)
    {
        if (env.Bool("MAIL_STARTTLS", defaultValue: true))
            return true;
        if (hasLogin)
            throw SettingsError.Of("MAIL_STARTTLS", "must be true when MAIL_USERNAME or MAIL_PASSWORD is set.");
        return env.Required("APP_ENV") is "local" or "testing"
            ? false
            : throw SettingsError.Of("MAIL_STARTTLS", "must be true outside the environments local and testing.");
    }
}
