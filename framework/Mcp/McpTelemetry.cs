using Larasharp.Framework.Mcp.Server;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Mcp;

/// <summary>Zero-dependency OpenTelemetry-compatible tracing and metrics for MCP requests.</summary>
public static class McpTelemetry
{
    public const string SourceName = "Larasharp.Mcp";

    private static readonly Meter McpMeter = new(SourceName);
    private static readonly ActivitySource McpTrace = new(SourceName);
    private static readonly Counter<long> Requests = McpMeter.CreateCounter<long>("mcp.requests", "{request}");
    private static readonly Histogram<double> Duration = McpMeter.CreateHistogram<double>("mcp.request.duration", "s");

    internal static Activity? Start(string server, string method, string? primitive)
    {
        var activity = McpTrace.StartActivity($"mcp.{method}");
        activity?.SetTag("mcp.server", server);
        activity?.SetTag("mcp.method", method);
        activity?.SetTag("mcp.primitive", primitive);
        return activity;
    }

    internal static void Record(Activity? activity, string server, string method, string? primitive, string outcome, TimeSpan elapsed)
    {
        activity?.SetTag("mcp.outcome", outcome);
        if (outcome == McpOperation.Failed)
            activity?.SetStatus(ActivityStatusCode.Error);
        var tags = new TagList
        {
            { "mcp.server", server },
            { "mcp.method", method },
            { "mcp.primitive", primitive },
            { "mcp.outcome", outcome },
        };
        Requests.Add(1, tags);
        Duration.Record(elapsed.TotalSeconds, tags);
    }
}
