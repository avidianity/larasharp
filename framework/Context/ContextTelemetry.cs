using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Context;

/// <summary>Zero-dependency OpenTelemetry-compatible tracing and metrics for execution context propagation.</summary>
public static class ContextTelemetry
{
    public const string SourceName = "Larasharp.Context";

    private static readonly Meter Meter = new(SourceName);
    private static readonly ActivitySource Source = new(SourceName);
    private static readonly Counter<long> Dehydrates = Meter.CreateCounter<long>("context.dehydrates", "{operation}");
    private static readonly Counter<long> Hydrates = Meter.CreateCounter<long>("context.hydrates", "{operation}");

    internal static Activity? StartScope(string operation)
    {
        var activity = Source.StartActivity($"context.{operation}", ActivityKind.Internal);
        activity?.SetTag("context.operation", operation);
        return activity;
    }

    internal static void RecordDehydrate(int visibleCount, int hiddenCount) =>
        Dehydrates.Add(1, CreateTags(visibleCount, hiddenCount));

    internal static void RecordHydrate(int visibleCount, int hiddenCount) =>
        Hydrates.Add(1, CreateTags(visibleCount, hiddenCount));

    private static TagList CreateTags(int visibleCount, int hiddenCount) =>
        new()
        {
            { "context.has_visible", visibleCount > 0 },
            { "context.has_hidden", hiddenCount > 0 },
        };
}
