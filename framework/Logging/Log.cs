using Larasharp.Framework.Context.Contracts;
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
    private readonly Log root;
    private readonly bool derived;
    private readonly LogOptions options;
    private readonly Clock clock;
    private readonly LogContext context;
    private readonly IContextRepository? executionContext;
    private readonly Func<string, ILogDriver> resolve;
    private readonly Func<string, ILogDriver?>? tryResolve;
    private readonly ILogDriver? fixedDriver;
    private readonly Severity? fixedThreshold;
    private readonly ConcurrentQueue<ILogListener> listeners;
    private string ChannelName { get; }

    public Log(LogOptions options, Clock clock, LogFiles files, LogContext context, ILogger? exporter = null)
        : this(options, clock, files, context, exporter, executionContext: null) { }

    public Log(
        LogOptions options,
        Clock clock,
        LogFiles files,
        LogContext context,
        ILogger? exporter,
        IContextRepository? executionContext)
        : this(options ?? throw new ArgumentNullException(nameof(options)), clock, context,
            CreateCachedResolver(options, files, exporter), executionContext: executionContext) { }

    internal Log(
        LogOptions options,
        Clock clock,
        LogContext context,
        Func<string, ILogDriver> resolve,
        Func<string, ILogDriver?>? tryResolve = null,
        IEnumerable<ILogListener>? initialListeners = null,
        IContextRepository? executionContext = null)
    {
        root = this;
        this.options = options;
        this.clock = clock;
        this.context = context;
        this.executionContext = executionContext;
        this.resolve = resolve;
        this.tryResolve = tryResolve;
        ChannelName = options.Channel;
        Channels = new(StringComparer.Ordinal) { [ChannelName] = this };
        Shared = new(StringComparer.Ordinal);
        listeners = new ConcurrentQueue<ILogListener>(initialListeners ?? []);
    }

    private Log(
        Log parent,
        string channel,
        ILogDriver? fixedDriver = null,
        Severity? fixedThreshold = null,
        IEnumerable<KeyValuePair<string, string>>? initialLocal = null,
        bool derived = false)
    {
        root = parent.root;
        this.derived = derived;
        options = parent.options;
        clock = parent.clock;
        context = parent.context;
        executionContext = parent.executionContext;
        resolve = parent.resolve;
        tryResolve = parent.tryResolve;
        this.fixedDriver = fixedDriver;
        this.fixedThreshold = fixedThreshold;
        ChannelName = channel;
        Shared = parent.Shared;
        Channels = parent.Channels;
        listeners = parent.listeners;
        if (initialLocal is not null)
        {
            foreach (var pair in initialLocal)
                local[pair.Key] = pair.Value;
        }
    }

    private ConcurrentDictionary<string, string> Shared { get; }
    private readonly ConcurrentDictionary<string, string> local = new(StringComparer.Ordinal);
    private ConcurrentDictionary<string, Log> Channels { get; }

    public Log Channel(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!IsKnownChannel(name))
            throw new ArgumentOutOfRangeException(nameof(name));
        var target = Channels.GetOrAdd(name, key => new Log(root, key));
        return derived ? new Log(target, name, initialLocal: MergeLocal(target.local, local), derived: true) : target;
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
        return new Log(this, "stack", new StackLogDriver(channels.ToArray(), options, resolve), Severity.Debug, derived ? local : null, derived);
    }

    /// <summary>Builds an on-demand log channel backed by <paramref name="driver"/>.</summary>
    public Log Build(ILogDriver driver, Severity level = Severity.Debug)
    {
        ArgumentNullException.ThrowIfNull(driver);
        return new Log(this, "custom", driver, level, derived ? local : null, derived);
    }

    /// <summary>Builds an on-demand single-file log channel writing JSON lines to <paramref name="filePath"/>.</summary>
    public Log BuildSingle(string filePath, Severity level = Severity.Debug) =>
        new(this, "single", new SinglePathLogDriver(filePath), level, derived ? local : null, derived);

    /// <summary>Builds an on-demand daily rotating log channel under <paramref name="directory"/>.</summary>
    public Log BuildDaily(string directory, int retentionDays = 14, Severity level = Severity.Debug) =>
        new(this, "daily", new SinglePathLogDriver(directory, retentionDays), level, derived ? local : null, derived);

    /// <summary>Registers a listener notified after every accepted log entry is written.</summary>
    public void Listen(Action<LogEntry> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        listeners.Enqueue(new SyncListener(listener));
    }

    /// <summary>Registers an asynchronous listener notified after every accepted log entry is written.</summary>
    public void Listen(Func<LogEntry, CancellationToken, ValueTask> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        listeners.Enqueue(new AsyncListener(listener));
    }

    /// <summary>Returns a derived logger with an extra context entry without mutating this channel.</summary>
    public Log With(string key, object value)
    {
        var child = new Log(this, ChannelName, fixedDriver, fixedThreshold, local, derived: true);
        child.WithContext(key, value);
        return child;
    }

    /// <summary>Returns a derived logger with extra context entries without mutating this channel.</summary>
    public Log With(IEnumerable<KeyValuePair<string, object>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var child = new Log(this, ChannelName, fixedDriver, fixedThreshold, local, derived: true);
        child.WithContext(values);
        return child;
    }

    public void ShareContext(string key, object value) => Add(Shared, key, value);

    public void ShareContext(IEnumerable<KeyValuePair<string, object>> values) => AddRange(Shared, values);

    public IReadOnlyDictionary<string, string> SharedContext() => new Dictionary<string, string>(Shared, StringComparer.Ordinal);

    public void FlushSharedContext() => Shared.Clear();

    public void WithStatus(int status) => WithContext("status", status.ToString(CultureInfo.InvariantCulture));

    public void WithContext(string key, object value) => Add(local, key, value);

    public void WithContext(IEnumerable<KeyValuePair<string, object>> values) => AddRange(local, values);

    public void WithoutContext() => local.Clear();

    public void WithoutContext(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        local.TryRemove(key, out _);
    }

    public void WithoutContext(params string[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
            WithoutContext(key);
    }

    public Task EmergencyAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Emergency, eventName, cancellationToken);

    public Task AlertAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Alert, eventName, cancellationToken);

    public Task CriticalAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Critical, eventName, cancellationToken);

    public Task CriticalAsync(string eventName, Exception exception, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Critical, eventName, exception, null, cancellationToken);

    public Task ErrorAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Error, eventName, cancellationToken);

    public Task ErrorAsync(string eventName, Exception exception, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Error, eventName, exception, null, cancellationToken);

    public Task WarningAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Warning, eventName, cancellationToken);

    public Task NoticeAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Notice, eventName, cancellationToken);

    public Task InfoAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Info, eventName, cancellationToken);

    public Task DebugAsync(string eventName, CancellationToken cancellationToken = default) =>
        WriteAsync(Severity.Debug, eventName, cancellationToken);

    public Task WriteAsync(Severity severity, string eventName, CancellationToken cancellationToken = default) =>
        WriteCoreAsync(severity, eventName, exception: null, callContext: null, cancellationToken);

    public Task WriteAsync(
        Severity severity,
        string eventName,
        IEnumerable<KeyValuePair<string, object>>? callContext,
        CancellationToken cancellationToken = default) =>
        WriteCoreAsync(severity, eventName, exception: null, callContext, cancellationToken);

    public Task WriteAsync(
        Severity severity,
        string eventName,
        Exception exception,
        IEnumerable<KeyValuePair<string, object>>? callContext = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return WriteCoreAsync(severity, eventName, exception, callContext, cancellationToken);
    }

    private async Task WriteCoreAsync(
        Severity severity,
        string eventName,
        Exception? exception,
        IEnumerable<KeyValuePair<string, object>>? callContext,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        if (eventName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
            throw new ArgumentException("Use a stable event name.", nameof(eventName));
        var threshold = fixedThreshold ?? options.LevelFor(ChannelName);
        if (severity > threshold)
            return;
        var now = clock.Now();
        var line = FormatLine(now, severity, eventName, exception, callContext);
        cancellationToken.ThrowIfCancellationRequested();
        var entry = new LogEntry(now, severity, eventName, line);
        var driver = fixedDriver ?? resolve(ChannelName);
        await driver.WriteAsync(entry, cancellationToken).ConfigureAwait(false);
        foreach (var listener in listeners)
            await listener.OnLoggedAsync(entry, cancellationToken).ConfigureAwait(false);
    }

    private static Func<string, ILogDriver> CreateCachedResolver(LogOptions options, LogFiles files, ILogger? exporter)
    {
        var drivers = new ConcurrentDictionary<string, ILogDriver>(StringComparer.Ordinal);
        Func<string, ILogDriver> resolver = null!;
        resolver = name => drivers.GetOrAdd(name, key => LogDrivers.Create(key, options, files, exporter, resolver));
        return resolver;
    }

    private static Dictionary<string, string> MergeLocal(
        ConcurrentDictionary<string, string> target,
        ConcurrentDictionary<string, string> overrides)
    {
        var merged = new Dictionary<string, string>(target, StringComparer.Ordinal);
        foreach (var pair in overrides)
            merged[pair.Key] = pair.Value;
        return merged;
    }

    private bool IsKnownChannel(string name) =>
        options.Levels.ContainsKey(name) || tryResolve?.Invoke(name) is not null;

    private string FormatLine(
        DateTimeOffset now,
        Severity severity,
        string eventName,
        Exception? exception,
        IEnumerable<KeyValuePair<string, object>>? callContext)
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
        if (exception is not null)
            writer.WriteString("ExceptionType", exception.GetType().FullName ?? exception.GetType().Name);
        WriteDictionary(writer, "Shared", Shared);
        LogContextWriter.Write(writer, executionContext, local, callContext);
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

    private static void Add(ConcurrentDictionary<string, string> target, string key, object value) =>
        target[LogContextWriter.ValidateKey(key)] = LogContextWriter.Sanitize(key, value);

    private static void AddRange(ConcurrentDictionary<string, string> target, IEnumerable<KeyValuePair<string, object>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (var pair in values)
            Add(target, pair.Key, pair.Value);
    }

    private sealed class SyncListener(Action<LogEntry> callback) : ILogListener
    {
        public ValueTask OnLoggedAsync(LogEntry entry, CancellationToken cancellationToken = default)
        {
            callback(entry);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class AsyncListener(Func<LogEntry, CancellationToken, ValueTask> callback) : ILogListener
    {
        public ValueTask OnLoggedAsync(LogEntry entry, CancellationToken cancellationToken = default) =>
            callback(entry, cancellationToken);
    }
}
