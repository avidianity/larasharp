using System.Diagnostics;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaHttpAttributionBridge : IDisposable
{
    private const string HttpClientSourceName = "System.Net.Http";
    private const string AspNetCoreSourceName = "Microsoft.AspNetCore";
    private const string ScopeRestorePropertyKey = "Larasharp.Tia.ScopeRestore";

    private static readonly Lock PropagatorGate = new();

    private readonly DistributedContextPropagator? previousPropagator;
    private readonly TiaDistributedContextPropagator? installedPropagator;
    private readonly ActivityListener listener;
    private int disposed;

    internal TiaHttpAttributionBridge()
    {
        lock (PropagatorGate)
        {
            var current = DistributedContextPropagator.Current;
            if (current is not TiaDistributedContextPropagator)
            {
                previousPropagator = current;
                installedPropagator = new TiaDistributedContextPropagator(current);
                DistributedContextPropagator.Current = installedPropagator;
            }
        }

        listener = new ActivityListener
        {
            ShouldListenTo = static source =>
                string.Equals(source.Name, HttpClientSourceName, StringComparison.Ordinal)
                || string.Equals(source.Name, AspNetCoreSourceName, StringComparison.Ordinal),
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.PropagationData,
            SampleUsingParentId = static (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.PropagationData,
            ActivityStarted = OnActivityStarted,
            ActivityStopped = OnActivityStopped,
        };
        ActivitySource.AddActivityListener(listener);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        listener.Dispose();
        if (installedPropagator is not null && previousPropagator is not null)
        {
            lock (PropagatorGate)
            {
                if (ReferenceEquals(DistributedContextPropagator.Current, installedPropagator))
                    DistributedContextPropagator.Current = previousPropagator;
            }
        }
    }

    private static void OnActivityStarted(Activity activity)
    {
        if (!string.Equals(activity.Source.Name, AspNetCoreSourceName, StringComparison.Ordinal))
            return;

        var slotId = TiaDistributedContextPropagator.ConsumePendingExtractedSlot();
        if (slotId <= 0)
            return;

        var scope = TiaRuntime.Current?.TryGetScopeBySlot(slotId);
        if (scope is null)
            return;

        var previous = TiaRuntime.SwapExplicitScope(scope);
        activity.SetCustomProperty(ScopeRestorePropertyKey, new ScopeRestoreToken(previous));
    }

    private static void OnActivityStopped(Activity activity)
    {
        if (activity.GetCustomProperty(ScopeRestorePropertyKey) is not ScopeRestoreToken token)
            return;

        activity.SetCustomProperty(ScopeRestorePropertyKey, null);
        _ = TiaRuntime.SwapExplicitScope(token.Previous);
    }

    private sealed class ScopeRestoreToken(TiaScope? previous)
    {
        internal TiaScope? Previous { get; } = previous;
    }
}
