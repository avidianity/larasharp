using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Larasharp.Platform.Core;

public enum Severity { Emergency, Alert, Critical, Error, Warning, Notice, Info, Debug }

public sealed record LogContext(string RequestId, string Build, string ClientVersion, AccessActor? Actor);

public sealed class Log(LogOptions options, Clock clock, LogFiles files, LogContext context, ILogger? exporter = null)
{
    private Dictionary<string, string> Shared { get; init; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> local = new(StringComparer.Ordinal);
    private string channel = options.Channel;

    public Log Channel(string name)
    {
        if (!options.Levels.ContainsKey(name))
            throw new ArgumentOutOfRangeException(nameof(name));
        return new(options, clock, files, context, exporter) { channel = name, Shared = Shared };
    }

    public void ShareContext(string key, object value) => Add(Shared, key, value);

    public void WithContext(string key, object value) => Add(local, key, value);

    public async Task WriteAsync(Severity severity, string eventName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        if (eventName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
            throw new ArgumentException("Use a stable event name.", nameof(eventName));
        if (severity > options.Levels[channel])
            return;
        var now = clock.Now();
        var line = JsonSerializer.Serialize(new
        {
            Timestamp = now, Level = severity.ToString(), Event = eventName,
            context.RequestId, context.Build, context.ClientVersion, Actor = context.Actor?.Name,
            TraceId = Activity.Current?.TraceId.ToString(), SpanId = Activity.Current?.SpanId.ToString(),
            Shared, Context = local,
        });
        IReadOnlyList<string> targets = channel == "stack" ? options.Stack : [channel];
        foreach (var target in targets)
            if (severity <= options.Levels[target])
                await SendAsync(target, severity, DateOnly.FromDateTime(now.UtcDateTime), line, cancellationToken)
                    .ConfigureAwait(false);
    }

    private Task SendAsync(string target, Severity severity, DateOnly date, string line, CancellationToken token)
    {
        switch (target)
        {
            case "null":
                return Task.CompletedTask;
            case "stderr":
                return Console.Error.WriteLineAsync(line.AsMemory(), token);
            case "otel":
                var logger = exporter ?? throw new InvalidOperationException("Missing telemetry exporter.");
                Export(logger, severity, line);
                return Task.CompletedTask;
            default:
                return files.AppendAsync(target == "daily", date, options.DailyDays, line, token);
        }
    }

    private static void Export(ILogger logger, Severity severity, string line)
    {
        var level = severity switch
        {
            <= Severity.Critical => LogLevel.Critical,
            Severity.Error => LogLevel.Error,
            Severity.Warning => LogLevel.Warning,
            Severity.Debug => LogLevel.Debug,
            _ => LogLevel.Information,
        };
        logger.Log(level, new EventId((int)severity), line, null, static (state, _) => state);
    }

    private static bool Sensitive(string key) =>
        key.Contains("body", StringComparison.OrdinalIgnoreCase)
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
