using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Support;
using System.Collections.Frozen;

namespace Larasharp.Framework.Logging;

/// <summary>The settings of structured logging channels and thresholds.</summary>
public sealed record LogOptions(
    string Channel,
    IReadOnlyList<string> Stack,
    int DailyDays,
    FrozenDictionary<string, Severity> Levels) : ISettings<LogOptions>
{
    private const int DefaultDailyDays = 14;
    private const int MaxDailyDays = 36500;

    internal static readonly string[] BuiltInChannels = ["daily", "single", "stderr", "stdout", "null"];

    /// <inheritdoc />
    public static string Section => "logging";

    public Severity DefaultLevel { get; init; } = Severity.Info;

    public Secret? SlackWebhook { get; init; }

    public Severity LevelFor(string channel) =>
        Levels.TryGetValue(channel, out var level) ? level : DefaultLevel;

    /// <inheritdoc />
    public static LogOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var channel = env.String("LOG_CHANNEL", "stack");
        var stack = env.List("LOG_STACK", ["daily"], keepEmpty: true);
        var minimum = env.Enum("LOG_LEVEL", Severity.Info);
        var dailyDays = env.Int("LOG_DAILY_DAYS", DefaultDailyDays);
        var levelKeys = IndexChannelLevelKeys(env);
        var levels = BuiltInChannels
            .Concat(["otel", "opentelemetry"])
            .Concat(stack)
            .Concat(levelKeys.Keys)
            .Append(channel)
            .Append("slack")
            .Append("stack")
            .Distinct(StringComparer.Ordinal)
            .ToFrozenDictionary(
                name => name,
                name => ResolveChannelLevel(env, name, levelKeys, minimum),
                StringComparer.Ordinal);
        return new(channel, stack, dailyDays, levels)
        {
            DefaultLevel = minimum,
            SlackWebhook = env.OptionalSecret("LOG_SLACK_WEBHOOK_URL"),
        };
    }

    /// <summary>Checks the selected channels, retention days, and Slack webhook.</summary>
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        CheckChannel();
        CheckStack();
        if (DailyDays is < 1 or > MaxDailyDays)
            throw SettingsError.Of("LOG_DAILY_DAYS", $"must be between 1 and {MaxDailyDays}.");
        if (UsesSlack())
            CheckSlackWebhook();
        CheckDrivers(services);
    }

    private void CheckChannel()
    {
        if (string.IsNullOrWhiteSpace(Channel))
            throw SettingsError.Missing("LOG_CHANNEL");
        if (!DriverName.IsValid(Channel))
            throw SettingsError.Of("LOG_CHANNEL", "must be a valid channel name.");
    }

    private void CheckStack()
    {
        if (Channel == "stack" && Stack.Count == 0)
            throw SettingsError.Missing("LOG_STACK");
        if (Stack.Distinct(StringComparer.Ordinal).Count() != Stack.Count
            || Stack.Contains("stack", StringComparer.Ordinal)
            || Stack.Any(static name => !DriverName.IsValid(name)))
        {
            throw SettingsError.Of("LOG_STACK", "must be a list of distinct channel names without 'stack'.");
        }
    }

    private bool UsesSlack() =>
        Channel == "slack"
        || (Channel == "stack" && Stack.Contains("slack", StringComparer.Ordinal))
        || SlackWebhook is not null;

    private void CheckDrivers(IServiceProvider services)
    {
        if (services.GetService<IServiceProviderIsKeyedService>() is null)
            return;
        var active = Channel == "stack" ? Stack.Append(Channel) : [Channel];
        foreach (var name in active)
            services.CheckDriver<ILogDriver>(name == Channel ? "LOG_CHANNEL" : "LOG_STACK", name);
    }

    private void CheckSlackWebhook()
    {
        if (SlackWebhook is null || SlackWebhook.IsEmpty)
            throw SettingsError.Missing("LOG_SLACK_WEBHOOK_URL");
        if (!Uri.TryCreate(SlackWebhook.Reveal(), UriKind.Absolute, out var uri) || !IsValidSlackWebhookUri(uri))
            throw SettingsError.Of("LOG_SLACK_WEBHOOK_URL", "must be a valid Slack incoming webhook URL.");
    }

    private static bool IsValidSlackWebhookUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0
        && uri.Host is "hooks.slack.com" or "hooks.slack-gov.com"
        && HasValidSlackWebhookPath(uri);

    private static bool HasValidSlackWebhookPath(Uri uri) =>
        uri.AbsolutePath.StartsWith("/services/", StringComparison.Ordinal)
        && uri.Segments.Length == 5
        && !uri.AbsolutePath.EndsWith('/', StringComparison.Ordinal)
        && uri.Segments.Skip(1).All(static segment => segment.Trim('/').Length > 0);

    private static Dictionary<string, string> IndexChannelLevelKeys(Env env)
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in env.Keys("LOG_", "_LEVEL"))
        {
            var channel = ToAsciiLower(key[4..^6]);
            if (!DriverName.IsValid(channel))
                continue;
            if (!keys.TryAdd(channel, key))
                throw SettingsError.Of(key, "sets the level of a channel that another variable already sets.");
        }
        return keys;
    }

    private static Severity ResolveChannelLevel(Env env, string name, Dictionary<string, string> levelKeys, Severity minimum)
    {
        var fallback = name == "stack" ? Severity.Debug : minimum;
        var key = levelKeys.TryGetValue(name, out var exact) ? exact : $"LOG_{name.ToUpperInvariant()}_LEVEL";
        return env.Enum(key, fallback);
    }

    private static string ToAsciiLower(string value) =>
        string.Create(value.Length, value, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = char.IsAsciiLetterUpper(source[i]) ? (char)(source[i] + 32) : source[i];
        });
}
