using System.Diagnostics;
using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Tia;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerSession")]
public sealed class TiaHttpBridgeTests
{
    [Fact]
    public void PropagatorInjectsSlotExtractsCleanlyAndPreservesTraceparentAndBaggage()
    {
        var tempRoot = RunnerFixtureHarness.CreateTempDirectory();
        var originalPropagator = DistributedContextPropagator.Current;
        try
        {
            using var runtime = TiaRuntime.BeginSession(tempRoot);
            var activePropagator = Assert.IsType<TiaDistributedContextPropagator>(DistributedContextPropagator.Current);
            Assert.Same(originalPropagator, activePropagator.Inner);
            Assert.Contains(TiaDistributedContextPropagator.SlotHeaderName, activePropagator.Fields);

            // Second bridge while first is active does not double-wrap and disposes idempotently.
            using (var nested = new TiaHttpAttributionBridge())
            {
                Assert.Same(activePropagator, DistributedContextPropagator.Current);
                nested.Dispose();
            }

            // Null setter/getter and unattributed scope are handled safely.
            activePropagator.Inject(null, null, null);
            activePropagator.ExtractTraceIdAndState(null, null, out var emptyId, out var emptyState);
            Assert.Null(emptyId);
            Assert.Null(emptyState);
            Assert.Equal(0L, TiaDistributedContextPropagator.ConsumePendingExtractedSlot());

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var activity = new Activity("test-client");
            activity.Start();
            activity.AddBaggage("tenant", "acme");

            // With no explicit/test scope (null outside test context override), globalUnattributed yields no slot header.
            var scopeA = runtime.GetOrCreateTestScope("test-a");
            var scopeB = runtime.GetOrCreateTestScope("test-b");

            using (TiaRuntime.PushExplicitScope(scopeA))
            {
                activePropagator.Inject(activity, headers, static (carrier, name, value) =>
                {
                    if (carrier is Dictionary<string, string> map && value is not null)
                        map[name] = value;
                });
            }

            Assert.True(headers.ContainsKey("traceparent"));
            Assert.True(headers.ContainsKey(TiaDistributedContextPropagator.SlotHeaderName));
            var slotA = headers[TiaDistributedContextPropagator.SlotHeaderName];

            // Extract preserves traceparent & baggage and stages slotA.
            activePropagator.ExtractTraceIdAndState(headers, GetHeader, out var extractedTraceId, out _);
            Assert.Equal(headers["traceparent"], extractedTraceId);
            var baggage = activePropagator.ExtractBaggage(headers, GetHeader)?.ToArray();
            Assert.NotNull(baggage);
            Assert.Contains(baggage, static pair => pair.Key == "tenant" && pair.Value == "acme");

            // Simulate ASP.NET Core ActivitySource starting/stopping a request -> pushes scopeA, records hit, restores on stop!
            using var aspNetSource = new ActivitySource("Microsoft.AspNetCore");
            using var httpSource = new ActivitySource("System.Net.Http");
            using (var clientAct = httpSource.StartActivity("System.Net.Http.HttpRequestOut"))
                Assert.NotNull(clientAct);

            using (var reqAct = aspNetSource.StartActivity("Microsoft.AspNetCore.Hosting.HttpRequestIn"))
            {
                Assert.NotNull(reqAct);
                TiaProbe.Hit(7);
            }

            Assert.True(TiaBitset.HasBit(scopeA.Snapshot(), 7));
            Assert.False(TiaBitset.HasBit(scopeB.Snapshot(), 7));

            // Subsequent headerless request on the same thread clears pending slot and never leaks scopeA!
            var emptyHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            activePropagator.ExtractTraceIdAndState(emptyHeaders, GetHeader, out _, out _);
            using (var headerlessAct = aspNetSource.StartActivity("Microsoft.AspNetCore.Hosting.HttpRequestIn"))
            {
                Assert.NotNull(headerlessAct);
                TiaProbe.Hit(9);
            }

            Assert.False(TiaBitset.HasBit(scopeA.Snapshot(), 9));

            // Unknown slot ID (e.g. 99999) does not push any scope.
            var unknownHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [TiaDistributedContextPropagator.SlotHeaderName] = "99999",
            };
            activePropagator.ExtractTraceIdAndState(unknownHeaders, GetHeader, out _, out _);
            using (var unknownAct = aspNetSource.StartActivity("Microsoft.AspNetCore.Hosting.HttpRequestIn"))
            {
                Assert.NotNull(unknownAct);
                TiaProbe.Hit(11);
            }

            Assert.False(TiaBitset.HasBit(scopeA.Snapshot(), 11));
            Assert.NotEqual("0", slotA);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempRoot);
        }

        Assert.Same(originalPropagator, DistributedContextPropagator.Current);
    }

    private static void GetHeader(object? carrier, string fieldName, out string? fieldValue, out IEnumerable<string>? fieldValues)
    {
        fieldValues = null;
        fieldValue = carrier is Dictionary<string, string> map && map.TryGetValue(fieldName, out var found) ? found : null;
    }
}
