using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy;

/// <summary>Continues the trace in another tenant without the baggage, which the framework cannot tell from tenant data.</summary>
internal static class TenancyTelemetry
{
    internal const string SourceName = "Larasharp.Tenancy";
    private const string SpanName = "tenancy.switch";
    private static readonly ActivitySource Source = new(SourceName);

    /// <summary>Starts a span without a parent object, because an activity reads the baggage of its parents. Returns null without baggage.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The caller disposes the span.")]
    internal static Activity? StartWithoutBaggage()
    {
        if (Activity.Current is not { } outer || !outer.Baggage.Any())
            return null;
        return Source.StartActivity(SpanName, ActivityKind.Internal, outer.Context)
            ?? new Activity(SpanName).SetParentId(outer.TraceId, outer.SpanId, outer.ActivityTraceFlags).Start();
    }
}
