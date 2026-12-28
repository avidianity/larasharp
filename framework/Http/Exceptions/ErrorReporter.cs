using Larasharp.Framework.Foundation.Isolation;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Exceptions;

/// <summary>
/// Reports every 5xx to the log once per window for identical errors of one isolation scope, and counts 401 and 403 responses.
/// 4xx responses are not reported.
/// </summary>
internal sealed partial class ErrorReporter : IDisposable
{
    /// <summary>The meter that carries HTTP framework metrics.</summary>
    public const string MeterName = "Larasharp.Http";

    internal const int MaxTracked = 4096;

    internal int TrackedCount => lastReported.Count;

    private readonly ConcurrentDictionary<string, DateTimeOffset> lastReported = new(StringComparer.Ordinal);
    private readonly Lock insertGate = new();
    private readonly ILogger<ErrorReporter> logger;
    private readonly TimeProvider time;
    private readonly TimeSpan window;
    private readonly Meter meter;
    private readonly Counter<long> denials;
    private long nextSweep;

    public ErrorReporter(ILogger<ErrorReporter> logger, TimeProvider time, IOptions<HttpOptions> options, IMeterFactory meters)
    {
        this.logger = logger;
        this.time = time;
        window = options.Value.ErrorReportWindow;
        meter = meters.Create(MeterName);
        denials = meter.CreateCounter<long>("http.server.denials", description: "Requests refused with 401 or 403.");
    }

    public void ReportStatus(int status)
    {
        if (status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden)
        {
            denials.Add(1, new KeyValuePair<string, object?>("status", status));
        }
    }

    public void Report(HttpContext context, HttpException error) =>
        Report(context, error, LogLevel.Error, contextData: null, countStatus: true);

    public void Report(
        HttpContext context,
        HttpException error,
        LogLevel level,
        IReadOnlyDictionary<string, object?>? contextData = null,
        bool countStatus = false,
        Exception? reported = null)
    {
        if (countStatus)
            ReportStatus(error.Status);
        if (ReportRoute(context, error, reported) is not { } route)
            return;
        using var scope = contextData is { Count: > 0 } ? logger.BeginScope(contextData) : null;
        ServerError(logger, level, error.InnerException ?? error, error.Status, error.Code, route, context.TraceIdentifier);
    }

    /// <summary>Claims this route for one report in the current isolation scope and reporting window.</summary>
    public string? ReportRoute(HttpContext context, HttpException error, Exception? reported)
    {
        if (error.Status < 500)
            return null;
        var cause = error.InnerException ?? error;
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? context.Request.Path.Value ?? string.Empty;
        var fingerprint = string.Join('|', error.Status, cause.GetType().FullName, cause.Message, route);
        return ShouldReport(IsolationFlow.ReportKey(reported ?? cause, fingerprint)) ? route : null;
    }

    public void Dispose() => meter.Dispose();

    private bool ShouldReport(string fingerprint)
    {
        var now = time.GetUtcNow();
        Sweep(now);
        if (TryRefreshExisting(fingerprint, now, out var reported))
        {
            return reported;
        }

        lock (insertGate)
        {
            if (TryRefreshExisting(fingerprint, now, out reported))
            {
                return reported;
            }

            if (AtCapacity(now))
            {
                return true;
            }

            lastReported[fingerprint] = now;
            return true;
        }
    }

    private bool TryRefreshExisting(string fingerprint, DateTimeOffset now, out bool reported)
    {
        while (lastReported.TryGetValue(fingerprint, out var last))
        {
            if (now - last < window)
            {
                reported = false;
                return true;
            }

            if (lastReported.TryUpdate(fingerprint, now, last))
            {
                reported = true;
                return true;
            }
        }

        reported = false;
        return false;
    }

    private bool AtCapacity(DateTimeOffset now)
    {
        if (lastReported.Count < MaxTracked)
        {
            return false;
        }

        EvictExpired(now);
        return lastReported.Count >= MaxTracked;
    }

    private void Sweep(DateTimeOffset now)
    {
        var scheduled = Interlocked.Read(ref nextSweep);
        var interval = window > TimeSpan.Zero ? window : TimeSpan.FromMinutes(1);
        if (now.UtcTicks < scheduled ||
            Interlocked.CompareExchange(ref nextSweep, (now + interval).UtcTicks, scheduled) != scheduled)
        {
            return;
        }

        EvictExpired(now);
    }

    private void EvictExpired(DateTimeOffset now)
    {
        foreach (var (key, last) in lastReported)
        {
            if (now - last >= window)
            {
                lastReported.TryRemove(new KeyValuePair<string, DateTimeOffset>(key, last));
            }
        }
    }

    [LoggerMessage(Message = "HTTP {Status} {Code} on {Route} for request {RequestId}")]
    private static partial void ServerError(ILogger logger, LogLevel level, Exception exception, int status, string code, string route, string requestId);
}
