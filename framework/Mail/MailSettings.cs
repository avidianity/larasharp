using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Support;
using System.Net.Mail;

namespace Larasharp.Framework.Mail;

/// <summary>The settings of outgoing email.</summary>
public sealed record MailSettings(string Mailer) : ISettings<MailSettings>
{
    private const int DefaultPort = 587;

    /// <inheritdoc />
    public static string Section => "mail";

    public string? From { get; init; }
    public string? FromName { get; init; }
    public string? AlwaysTo { get; init; }
    public string? AlwaysReplyTo { get; init; }
    public SmtpOptions Smtp { get; init; } = new("", DefaultPort);
    public Secret? SendGridApiKey { get; init; }
    public IReadOnlyList<string> FailoverMailers { get; init; } = [];
    public IReadOnlyList<string> RoundRobinMailers { get; init; } = [];

    /// <inheritdoc />
    public static MailSettings Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.String("MAIL_MAILER", ""))
        {
            From = env.OptionalString("MAIL_FROM_ADDRESS"),
            FromName = env.OptionalString("MAIL_FROM_NAME"),
            AlwaysTo = env.OptionalString("MAIL_ALWAYS_TO"),
            AlwaysReplyTo = env.OptionalString("MAIL_ALWAYS_REPLY_TO"),
            Smtp = new(
                env.String("MAIL_HOST", ""),
                env.Int("MAIL_PORT", DefaultPort),
                env.Bool("MAIL_STARTTLS", defaultValue: true),
                env.OptionalString("MAIL_USERNAME"),
                env.OptionalSecret("MAIL_PASSWORD")),
            SendGridApiKey = env.OptionalSecret("SENDGRID_API_KEY"),
            FailoverMailers = env.List("MAIL_FAILOVER_MAILERS", keepEmpty: true),
            RoundRobinMailers = env.List("MAIL_ROUNDROBIN_MAILERS", keepEmpty: true),
        };
    }

    /// <summary>Checks the values that the selected mailers need, and those of SMTP and SendGrid when they are configured.</summary>
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(Mailer))
            throw SettingsError.Missing("MAIL_MAILER");
        CheckPools();
        CheckAddress("MAIL_FROM_ADDRESS", From);
        CheckLine("MAIL_FROM_NAME", FromName);
        CheckAddress("MAIL_ALWAYS_TO", AlwaysTo);
        CheckAddress("MAIL_ALWAYS_REPLY_TO", AlwaysReplyTo);
        var usesSmtp = Uses("smtp") || Smtp.Host.Length > 0;
        var usesSendGrid = Uses("sendgrid") || SendGridApiKey is not null;
        if ((usesSmtp || usesSendGrid) && From is null)
            throw SettingsError.Missing("MAIL_FROM_ADDRESS");
        if (usesSmtp)
            CheckSmtp(services);
        if (usesSendGrid && SendGridApiKey is null)
            throw SettingsError.Missing("SENDGRID_API_KEY");

        // The factory of this package checks the names of the mailers. A transport of the application needs no name.
        _ = services.GetService<IMailTransport>();
    }

    private bool Uses(string mailer) =>
        Mailer == mailer || FailoverMailers.Concat(RoundRobinMailers).Contains(mailer, StringComparer.Ordinal);

    private void CheckPools()
    {
        CheckPool("MAIL_FAILOVER_MAILERS", "failover", FailoverMailers);
        CheckPool("MAIL_ROUNDROBIN_MAILERS", "roundrobin", RoundRobinMailers);
        if (FailoverMailers.Contains("roundrobin", StringComparer.Ordinal) && RoundRobinMailers.Contains("failover", StringComparer.Ordinal))
            throw SettingsError.Of("MAIL_FAILOVER_MAILERS", "and MAIL_ROUNDROBIN_MAILERS must not contain each other.");
    }

    private void CheckPool(string setting, string pool, IReadOnlyList<string> names)
    {
        if (Mailer == pool && names.Count == 0)
            throw SettingsError.Missing(setting);
        if (!names.All(DriverName.IsValid))
            throw SettingsError.Of(setting, "must be a list of mailer names, separated by commas.");
        if (names.Contains(pool, StringComparer.Ordinal))
            throw SettingsError.Of(setting, $"must not contain '{pool}'.");
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count)
            throw SettingsError.Of(setting, "must not contain a mailer twice.");
    }

    private static void CheckAddress(string setting, string? value)
    {
        CheckLine(setting, value);
        if (value is not null && !(MailAddress.TryCreate(value, out var address) && address.Address == value))
            throw SettingsError.Of(setting, "must be an email address without a name.");
    }

    private static void CheckLine(string setting, string? value)
    {
        if (value.AsSpan().ContainsAny('\r', '\n'))
            throw SettingsError.Of(setting, "must not contain a line break.");
    }

    private void CheckSmtp(IServiceProvider services)
    {
        if (Smtp.Host.Length == 0)
            throw SettingsError.Missing("MAIL_HOST");
        if (Uri.CheckHostName(Smtp.Host) == UriHostNameType.Unknown)
            throw SettingsError.Of("MAIL_HOST", "must be a host name or an IP address.");
        if (Smtp.Port is < 1 or > 65535)
            throw SettingsError.Of("MAIL_PORT", "must be between 1 and 65535.");
        var hasLogin = Smtp.Username is not null || Smtp.Password is not null;
        if (!Smtp.StartTls)
            CheckPlainText(services, hasLogin);
        if (hasLogin)
            CheckLogin();
    }

    private void CheckLogin()
    {
        if (Smtp.Username is null)
            throw SettingsError.Missing("MAIL_USERNAME");
        if (Smtp.Password is null)
            throw SettingsError.Missing("MAIL_PASSWORD");
    }

    private static void CheckPlainText(IServiceProvider services, bool hasLogin)
    {
        if (hasLogin)
            throw SettingsError.Of("MAIL_STARTTLS", "must be true when MAIL_USERNAME or MAIL_PASSWORD is set.");
        if (services.GetRequiredService<AppOptions>().Environment is not ("local" or "testing"))
            throw SettingsError.Of("MAIL_STARTTLS", "must be true outside the environments local and testing.");
    }
}
