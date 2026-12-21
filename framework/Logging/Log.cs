using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Logging.Drivers;
using Larasharp.Framework.Support;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Logging;

public sealed class Log : IStructuredLog
{
    private readonly LogOptions options;
    private readonly Clock clock;
    private readonly LogContext context;
    private readonly Func<string, ILogDriver> resolve;
    private readonly Func<string, ILogDriver?>? tryResolve;
    private readonly ILogDriver? fixedDriver;
    private string ChannelName { get; }

    public Log(LogOptions options, Clock clock, LogFiles files, LogContext context, ILogger? exporter = null)
        : this(options ?? throw new ArgumentNullException(nameof(options)), clock, context,
            name => LogDrivers.Create(name, options, files, exporter)) { }

    internal Log(
        LogOptions options,
        Clock clock,
        LogContext context,
        Func<string, ILogDriver> resolve,
        Func<string, ILogDriver?>? tryResolve = null)
    {
        this.options = options;
        this.clock = clock;
        this.context = context;
        this.resolve = resolve;
        this.tryResolve = tryResolve;
        ChannelName = options.Channel;
        Channels = new(StringComparer.Ordinal) { [ChannelName] = this };
        Shared = new(StringComparer.Ordinal);
    }

    private Log(Log parent, string channel, ILogDriver? fixedDriver = null)
    {
        options = parent.options;
        clock = parent.clock;
        context = parent.context;
        resolve = parent.resolve;
        tryResolve = parent.tryResolve;
        this.fixedDriver = fixedDriver;
        ChannelName = channel;
        Shared = parent.Shared;
        Channels = parent.Channels;
    }

    private ConcurrentDictionary<string, string> Shared { get; }
    private readonly ConcurrentDictionary<string, string> local = new(StringComparer.Ordinal);

    private ConcurrentDictionary<string, Log> Channels { get; }

    public Log Channel(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!IsKnownChannel(name))
            throw new ArgumentOutOfRangeException(nameof(name));
        return Channels.GetOrAdd(name, key => new Log(this, key));
    }

    /// <summary>Builds an on-demand stack that delivers accepted events to each named channel.</summary>
    public Log Stack(params string[] channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        if (channels.Length == 0)
            throw new ArgumentException("Provide at least one channel.", nameof(channels));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in channels)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (name == "stack" || !seen.Add(name))
                throw new ArgumentException($"Invalid stack channel '{name}'.", nameof(channels));
            if (!IsKnownChannel(name))
                throw new ArgumentOutOfRangeException(nameof(channels), name, $"Unknown log channel '{name}'.");
        }
        return new Log(this, "stack", new StackLogDriver(channels.ToArray(), options, resolve));
    }

    public void ShareContext(string key, object value) => Add(Shared, key, value);

    public void WithStatus(int status) => WithContext("status", status.ToString(CultureInfo.InvariantCulture));

    public void WithContext(string key, object value) => Add(local, key, value);

    public void WithoutContext(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        local.TryRemove(key, out _);
    }

    public Task EmergencyAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Emergency, eventName, cancellationToken);

    public Task AlertAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Alert, eventName, cancellationToken);

    public Task CriticalAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Critical, eventName, cancellationToken);

    public Task ErrorAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Error, eventName, cancellationToken);

    public Task WarningAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Warning, eventName, cancellationToken);

    public Task NoticeAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Notice, eventName, cancellationToken);

    public Task InfoAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Info, eventName, cancellationToken);

    public Task DebugAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Debug, eventName, cancellationToken);

    public async Task WriteAsync(Severity severity, string eventName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        if (eventName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
            throw new ArgumentException("Use a stable event name.", nameof(eventName));
        var threshold = fixedDriver is not null ? Severity.Debug : options.LevelFor(ChannelName);
        if (severity > threshold)
            return;
        var now = clock.Now();
        var line = FormatLine(now, severity, eventName);
        cancellationToken.ThrowIfCancellationRequested();
        var driver = fixedDriver ?? resolve(ChannelName);
        await driver.WriteAsync(new LogEntry(now, severity, eventName, line), cancellationToken).ConfigureAwait(false);
    }

    private bool IsKnownChannel(string name) =>
        options.Levels.ContainsKey(name) || tryResolve?.Invoke(name) is not null;

    private string FormatLine(DateTimeOffset now, Severity severity, string eventName)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteString("Timestamp", now);
        writer.WriteString("Level", severity.ToString());
        writer.WriteString("Event", eventName);
        writer.WriteString("RequestId", context.RequestId);
        writer.WriteString("Build", context.Build);
        writer.WriteString("ClientVersion", context.ClientVersion);
        writer.WriteString("Actor", context.Actor);
        writer.WriteString("TraceId", Activity.Current?.TraceId.ToString());
        writer.WriteString("SpanId", Activity.Current?.SpanId.ToString());
        WriteDictionary(writer, "Shared", Shared);
        WriteDictionary(writer, "Context", local);
        writer.WriteEndObject();
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteDictionary(Utf8JsonWriter writer, string name, ConcurrentDictionary<string, string> values)
    {
        writer.WriteStartObject(name);
        foreach (var pair in values)
            writer.WriteString(pair.Key, pair.Value);
        writer.WriteEndObject();
    }

    private static readonly string[] SensitiveKeys =
    [
        "body", "webhook", "api_key", "api-key", "apikey", "password", "secret",
        "token", "authorization", "cookie", "credential", "private_key", "passphrase",
    ];

    private static bool Sensitive(string key) =>
        SensitiveKeys.Any(term => key.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static void Add(ConcurrentDictionary<string, string> target, string key, object value)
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
