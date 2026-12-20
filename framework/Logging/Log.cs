using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Larasharp.Framework.Logging;

public sealed class Log
{
    private readonly LogOptions options;
    private readonly Clock clock;
    private readonly LogContext context;
    private readonly Func<string, ILogDriver> resolve;
    private string ChannelName { get; init; }

    public Log(LogOptions options, Clock clock, LogFiles files, LogContext context, ILogger? exporter = null)
        : this(options ?? throw new ArgumentNullException(nameof(options)), clock, context, name => LogDrivers.Create(name, options, files, exporter)) { }

    internal Log(LogOptions options, Clock clock, LogContext context, Func<string, ILogDriver> resolve)
    {
        this.options = options;
        this.clock = clock;
        this.context = context;
        this.resolve = resolve;
        ChannelName = options.Channel;
    }

    private Dictionary<string, string> Shared { get; init; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> local = new(StringComparer.Ordinal);

    public Log Channel(string name)
    {
        if (!options.Levels.ContainsKey(name))
            throw new ArgumentOutOfRangeException(nameof(name));
        return new(options, clock, context, resolve) { ChannelName = name, Shared = Shared };
    }

    public void ShareContext(string key, object value) => Add(Shared, key, value);

    public void WithStatus(int status) => WithContext("status", status.ToString(CultureInfo.InvariantCulture));

    public void WithContext(string key, object value) => Add(local, key, value);

    public async Task WriteAsync(Severity severity, string eventName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        if (eventName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
            throw new ArgumentException("Use a stable event name.", nameof(eventName));
        if (severity > options.Levels[ChannelName])
            return;
        var now = clock.Now();
        var line = JsonSerializer.Serialize(new
        {
            Timestamp = now, Level = severity.ToString(), Event = eventName,
            context.RequestId, context.Build, context.ClientVersion, Actor = context.Actor?.Name,
            TraceId = Activity.Current?.TraceId.ToString(), SpanId = Activity.Current?.SpanId.ToString(),
            Shared, Context = local,
        });
        cancellationToken.ThrowIfCancellationRequested();
        var driver = resolve(ChannelName);
        await driver.WriteAsync(new LogEntry(now, severity, eventName, line), cancellationToken).ConfigureAwait(false);
    }

    private static bool Sensitive(string key) =>
        key.Contains("body", StringComparison.OrdinalIgnoreCase)
        || key.Contains("webhook", StringComparison.OrdinalIgnoreCase)
        || key.Contains("api_key", StringComparison.OrdinalIgnoreCase)
        || key.Contains("apikey", StringComparison.OrdinalIgnoreCase)
        || key.Contains("password", StringComparison.OrdinalIgnoreCase)
        || key.Contains("secret", StringComparison.OrdinalIgnoreCase)
        || key.Contains("token", StringComparison.OrdinalIgnoreCase)
        || key.Contains("authorization", StringComparison.OrdinalIgnoreCase);

    private static void Add(Dictionary<string, string> target, string key, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        target[key] = value switch
        {
            Secret => "***",
            string text when !Sensitive(key) => text,
            _ => "***",
        };
    }
}
