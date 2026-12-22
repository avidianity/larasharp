using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Process;

/// <summary>Zero-dependency OpenTelemetry-compatible tracing and metrics for external process execution.</summary>
public static class ProcessTelemetry
{
    public const string SourceName = "Larasharp.Process";

    private static readonly ActivitySource TraceSource = new(SourceName);
    private static readonly Meter Metrics = new(SourceName);
    private static readonly Counter<long> Executions = Metrics.CreateCounter<long>(
        "process.executions",
        unit: "{execution}",
        description: "Started external process executions.");
    private static readonly Counter<long> Failures = Metrics.CreateCounter<long>(
        "process.failures",
        unit: "{failure}",
        description: "External process executions that exited non-zero or failed.");
    private static readonly Histogram<double> Duration = Metrics.CreateHistogram<double>(
        "process.duration",
        unit: "ms",
        description: "Duration of external process executions.");

    internal static Activity? StartExecution(string executable)
    {
        var activity = TraceSource.StartActivity("process.execute", ActivityKind.Client);
        activity?.SetTag("process.executable", executable);
        return activity;
    }

    internal static void RecordCompletion(Activity? activity, string executable, int exitCode, double durationMs)
    {
        var tags = CreateTags(executable);
        Executions.Add(1, tags);
        Duration.Record(durationMs, tags);
        activity?.SetTag("process.exit_code", exitCode);

        if (exitCode != 0)
        {
            var failureTags = CreateTags(executable);
            failureTags.Add("process.exit_code", exitCode);
            Failures.Add(1, failureTags);
            activity?.SetStatus(ActivityStatusCode.Error, $"Process exited with code {exitCode}.");
        }
    }

    internal static void RecordException(Activity? activity, string executable, Exception error, double durationMs)
    {
        var tags = CreateTags(executable);
        Executions.Add(1, tags);
        Duration.Record(durationMs, tags);

        var failureTags = CreateTags(executable);
        failureTags.Add("error.type", error.GetType().Name);
        Failures.Add(1, failureTags);

        activity?.SetStatus(ActivityStatusCode.Error, error.GetType().Name);
        activity?.SetTag("error.type", error.GetType().FullName);
    }

    private static TagList CreateTags(string executable) =>
        new() { { "process.executable", executable } };
}
