using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Exceptions;

/// <summary>
/// Reports every 5xx to the log once per window for identical errors, and counts 401 and 403 responses.
/// 4xx responses are not reported.
/// </summary>
internal sealed partial class ErrorReporter : IDisposable
{
    /// <summary>The meter that carries HTTP framework metrics.</summary>
    public const string MeterName = "Larasharp.Http";

    internal int TrackedCount => lastReported.Count;

    private readonly ConcurrentDictionary<string, DateTimeOffset> lastReported = new(StringComparer.Ordinal);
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

    public void Report(HttpContext context, HttpException error)
    {
        ReportStatus(error.Status);

        if (error.Status < 500)
        {
            return;
        }

        var cause = error.InnerException ?? error;
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? context.Request.Path.Value ?? string.Empty;
        if (ShouldReport(string.Join('|', error.Status, cause.GetType().FullName, cause.Message, route)))
        {
            ServerError(logger, cause, error.Status, error.Code, route, context.TraceIdentifier);
        }
    }

    public void Dispose() => meter.Dispose();

    private bool ShouldReport(string fingerprint)
    {
        var now = time.GetUtcNow();
        Sweep(now);
        var reported = false;
        lastReported.AddOrUpdate(
            fingerprint,
            _ =>
            {
                reported = true;
                return now;
            },
            (_, last) =>
            {
                reported = now - last >= window;
                return reported ? now : last;
            });
        return reported;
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

        foreach (var (key, last) in lastReported)
        {
            if (now - last >= window)
            {
                lastReported.TryRemove(new KeyValuePair<string, DateTimeOffset>(key, last));
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "HTTP {Status} {Code} on {Route} for request {RequestId}")]
    private static partial void ServerError(ILogger logger, Exception exception, int status, string code, string route, string requestId);
}
