using Larasharp.Framework.Context;
using Larasharp.Framework.Context.Contracts;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Context;

public sealed class ContextRepositoryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void VisibleOperationsManageValuesStacksCountersAndFiltering()
    {
        var context = new ContextRepository();
        Assert.True(context.IsEmpty());
        Assert.Empty(context.All());
        Assert.False(context.Has("tenant"));
        Assert.True(context.Missing("tenant"));
        Assert.Null(context.Get("tenant"));
        Assert.Equal("fallback", context.Get("tenant", "fallback"));
        Assert.Equal(42, context.Get("count", 42));
        Assert.Empty(context.Only("tenant"));
        Assert.Empty(context.Except("tenant"));
        Assert.Equal("miss", context.Pull("tenant", "miss"));
        Assert.Null(context.Pop("steps"));
        Assert.False(context.StackContains("steps", "init"));
        context.Forget("tenant");

        context
            .Add("tenant", "acme")
            .Add([
                new KeyValuePair<string, object?>("region", "us-east"),
                new KeyValuePair<string, object?>("nullable", null),
            ])
            .AddIf("tenant", "ignored")
            .AddIf("nullable", "ignored-null")
            .AddIf("plan", "enterprise");

        Assert.False(context.IsEmpty());
        Assert.True(context.Has("tenant"));
        Assert.True(context.Has("nullable"));
        Assert.False(context.Missing("plan"));
        Assert.Equal("acme", context.Get("tenant"));
        Assert.Equal("enterprise", context.Get<string>("plan"));
        Assert.Null(context.Get("nullable", "default"));
        Assert.Null(context.Get<string?>("nullable", "default"));
        Assert.Equal(99, context.Get("nullable", 99));

        // Stacks
        context.Push("steps", "validate", "charge").Push("steps", 7);
        Assert.True(context.StackContains("steps", "validate"));
        Assert.True(context.StackContains("steps", 7L));
        Assert.False(context.StackContains("steps", "missing"));
        Assert.Equal(7, context.Pop("steps"));
        Assert.Equal("charge", context.Pop("steps"));
        Assert.Equal("validate", context.Pop("steps"));
        Assert.Null(context.Pop("steps"));
        Assert.Throws<InvalidOperationException>(() => context.Push("tenant", "bad"));
        Assert.Null(context.Pop("tenant"));
        Assert.False(context.StackContains("tenant", "acme"));

        // Numeric stack equality with floats/decimals and nulls
        context.Push("mixed", null, 1.5d, "tag");
        Assert.True(context.StackContains("mixed", null));
        Assert.True(context.StackContains("mixed", 1.5m));
        Assert.True(context.StackContains("mixed", 1.5f));
        Assert.False(context.StackContains("mixed", 2.5d));
        Assert.False(context.StackContains("mixed", "other"));

        // Counters
        Assert.Equal(1L, context.Increment("retries"));
        Assert.Equal(6L, context.Increment("retries", 5));
        Assert.Equal(5L, context.Decrement("retries"));
        Assert.Equal(2L, context.Decrement("retries", 3));
        Assert.Equal(2, context.Get<int>("retries"));
        context.Add("non_int", "abc");
        Assert.Throws<InvalidOperationException>(() => context.Increment("non_int"));

        // Integer coercions for Increment across integral types
        context.Add("b", (byte)1);
        Assert.Equal(2L, context.Increment("b"));
        context.Add("sb", (sbyte)1);
        Assert.Equal(2L, context.Increment("sb"));
        context.Add("s", (short)1);
        Assert.Equal(2L, context.Increment("s"));
        context.Add("us", (ushort)1);
        Assert.Equal(2L, context.Increment("us"));
        context.Add("ui", (uint)1);
        Assert.Equal(2L, context.Increment("ui"));
        context.Add("ul", (ulong)1);
        Assert.Equal(2L, context.Increment("ul"));
        context.Add("null_counter", null);
        Assert.Equal(3L, context.Increment("null_counter", 3));

        // Only, Except, Pull, Forget, All
        var only = context.Only("tenant", "plan", "absent");
        Assert.Equal(2, only.Count);
        Assert.Equal("acme", only["tenant"]);
        Assert.Equal("enterprise", only["plan"]);

        var except = context.Except("tenant", "region", "nullable", "steps", "mixed", "retries", "non_int", "b", "sb", "s", "us", "ui", "ul", "null_counter");
        Assert.Single(except);
        Assert.Equal("enterprise", except["plan"]);

        Assert.Equal("enterprise", context.Pull("plan"));
        Assert.True(context.Missing("plan"));
        Assert.Equal("gone", context.Pull("plan", "gone"));

        context.Forget("tenant", "region");
        Assert.False(context.Has("tenant"));
        Assert.False(context.Has("region"));

        var snapshot = context.All();
        Assert.True(snapshot.ContainsKey("retries"));
    }

    [Fact]
    public void HiddenOperationsAreIsolatedFromVisibleNamespace()
    {
        var context = new ContextRepository();
        Assert.True(context.IsHiddenEmpty());
        Assert.Empty(context.AllHidden());
        Assert.False(context.HasHidden("secret_id"));
        Assert.True(context.MissingHidden("secret_id"));
        Assert.Equal("fallback", context.GetHidden("secret_id", "fallback"));
        Assert.Equal(10, context.GetHidden("secret_num", 10));
        Assert.Empty(context.OnlyHidden("secret_id"));
        Assert.Empty(context.ExceptHidden("secret_id"));
        Assert.Equal("miss", context.PullHidden("secret_id", "miss"));
        Assert.Null(context.PopHidden("audit"));
        Assert.False(context.HiddenStackContains("audit", "x"));
        context.ForgetHidden("secret_id");

        context
            .Add("shared_name", "visible_val")
            .AddHidden("shared_name", "hidden_val")
            .AddHidden([new KeyValuePair<string, object?>("trace_token", "tok-1")])
            .AddHiddenIf("shared_name", "ignored")
            .AddHiddenIf("extra", 77)
            .PushHidden("audit", "a", "b");

        Assert.False(context.IsEmpty());
        Assert.False(context.IsHiddenEmpty());
        Assert.Equal("visible_val", context.Get("shared_name"));
        Assert.Equal("hidden_val", context.GetHidden("shared_name"));
        Assert.Equal(77, context.GetHidden<int>("extra"));
        Assert.True(context.HasHidden("trace_token"));
        Assert.False(context.MissingHidden("trace_token"));
        Assert.False(context.Has("trace_token"));

        Assert.True(context.HiddenStackContains("audit", "a"));
        Assert.Equal("b", context.PopHidden("audit"));
        Assert.Equal("a", context.PopHidden("audit"));
        Assert.Null(context.PopHidden("audit"));

        var only = context.OnlyHidden("shared_name", "missing");
        Assert.Single(only);
        Assert.Equal("hidden_val", only["shared_name"]);

        var except = context.ExceptHidden("shared_name", "audit", "extra");
        Assert.Single(except);
        Assert.Equal("tok-1", except["trace_token"]);

        Assert.Equal("tok-1", context.PullHidden("trace_token"));
        Assert.True(context.MissingHidden("trace_token"));

        context.ForgetHidden("shared_name", "audit");
        Assert.False(context.HasHidden("shared_name"));
        Assert.True(context.Has("shared_name"));
        Assert.Single(context.AllHidden());

        context.Flush();
        Assert.True(context.IsEmpty());
        Assert.True(context.IsHiddenEmpty());
    }

    [Fact]
    public void TypedConversionAndWhenConditionalWorkCleanly()
    {
        var context = new ContextRepository();
        context.When(true, c => c.Add("branch", "true"), c => c.Add("branch", "false"));
        Assert.Equal("true", context.Get("branch"));
        context.When(false, c => c.Add("branch", "true"), c => c.Add("branch", "false"));
        Assert.Equal("false", context.Get("branch"));
        context.When(false, c => c.Add("untouched", "yes"));
        Assert.False(context.Has("untouched"));

        var rawElement = JsonSerializer.SerializeToElement(new SampleRecord("alpha", 12));
        context.Add("record_el", rawElement);
        context.Add("bad_int", "not-a-number");
        context.Add("num_str", "123");

        var parsed = context.Get<SampleRecord>("record_el");
        Assert.Equal(new SampleRecord("alpha", 12), parsed);
        Assert.Equal(-1, context.Get("bad_int", -1));
        Assert.Equal(123, context.Get("num_str", -1));

        // Validation guards
        Assert.Throws<ArgumentException>(() => context.Add(" ", "x"));
        Assert.Throws<ArgumentNullException>(() => context.Add(null!));
        Assert.Throws<ArgumentNullException>(() => context.Push("k", null!));
        Assert.Throws<ArgumentNullException>(() => context.Only(null!));
        Assert.Throws<ArgumentNullException>(() => context.Except(null!));
        Assert.Throws<ArgumentNullException>(() => context.Forget(null!));
        Assert.Throws<ArgumentNullException>(() => context.When(true, null!));
        Assert.Throws<ArgumentNullException>(() => context.Dehydrating(null!));
        Assert.Throws<ArgumentNullException>(() => context.Hydrated(null!));
    }

    [Fact]
    public async Task ScopeAsyncNestsRestoresOnExceptionAndIsolatesConcurrentFlows()
    {
        var context = new ContextRepository();
        context.Add("outer", "v1");
        context.Push("trail", "root");
        context.AddHidden("secret", "outer-secret");

        var returned = await context.ScopeAsync(
            async () =>
            {
                await Task.Yield();
                Assert.Equal("v1", context.Get("outer"));
                Assert.Equal("overlay", context.Get("scoped"));
                Assert.Equal("h1", context.GetHidden("scoped_hidden"));

                context.Add("outer", "mutated");
                context.Push("trail", "inner");

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    context.ScopeAsync(
                        async () =>
                        {
                            await Task.Yield();
                            context.Add("deep", "boom");
                            context.Flush();
                            Assert.True(context.IsEmpty());
                            throw new InvalidOperationException("scope failure");
                        },
                        data: new Dictionary<string, object?> { ["level"] = 2 })).ConfigureAwait(true);

                // Level 1 state is completely intact after Level 2 threw and flushed.
                Assert.Equal("mutated", context.Get("outer"));
                Assert.False(context.Has("deep"));
                Assert.True(context.StackContains("trail", "inner"));
                return 42;
            },
            data: new Dictionary<string, object?> { ["scoped"] = "overlay" },
            hidden: new Dictionary<string, object?> { ["scoped_hidden"] = "h1" });

        Assert.Equal(42, returned);
        Assert.Equal("v1", context.Get("outer"));
        Assert.False(context.Has("scoped"));
        Assert.False(context.HasHidden("scoped_hidden"));
        Assert.Equal("outer-secret", context.GetHidden("secret"));
        Assert.False(context.StackContains("trail", "inner"));
        Assert.True(context.StackContains("trail", "root"));

        await Assert.ThrowsAsync<ArgumentNullException>(() => context.ScopeAsync((Func<Task>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => context.ScopeAsync((Func<Task<int>>)null!));

        // Concurrent AsyncLocal isolation
        var fresh = new ContextRepository();
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t1 = Task.Run(async () =>
        {
            fresh.Add("worker", "one");
            fresh.AddHidden("pin", "111");
            await barrier.Task.WaitAsync(Token).ConfigureAwait(true);
            Assert.Equal("one", fresh.Get("worker"));
            Assert.Equal("111", fresh.GetHidden("pin"));
        }, Token);
        var t2 = Task.Run(async () =>
        {
            fresh.Add("worker", "two");
            fresh.AddHidden("pin", "222");
            barrier.SetResult();
            await Task.Yield();
            Assert.Equal("two", fresh.Get("worker"));
            Assert.Equal("222", fresh.GetHidden("pin"));
        }, Token);
        await Task.WhenAll(t1, t2);
        Assert.True(fresh.IsEmpty());
        Assert.True(fresh.IsHiddenEmpty());
    }

    [Fact]
    public void DehydrateHydrateHooksJsonRoundTripAndTelemetryWork()
    {
        var spans = new List<string>();
        var metrics = new List<string>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ContextTelemetry.SourceName,
            Sample = (ref _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity => spans.Add(activity.DisplayName),
        };
        ActivitySource.AddActivityListener(activityListener);
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == ContextTelemetry.SourceName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, _, _, _) => metrics.Add(instrument.Name));
        meterListener.Start();

        var context = new ContextRepository();
        Assert.True(context.Dehydrate().IsEmpty);

        var dehydratedHookRan = false;
        var hydratedHookRan = false;
        context.Dehydrating(c =>
        {
            dehydratedHookRan = true;
            c.Add("dehydrated_tag", "yes");
            c.Forget("transient");
        });
        context.Hydrated(c =>
        {
            hydratedHookRan = true;
            c.Add("hydrated_tag", "yes");
        });

        context
            .Add("name", "alice")
            .Add("count", 5)
            .Add("ratio", 1.25d)
            .Add("active", true)
            .Add("disabled", false)
            .Add("empty_val", null)
            .Add("transient", "local-only")
            .Add("meta", new SampleRecord("beta", 9))
            .Push("breadcrumbs", "a", "b")
            .AddHidden("tenant_secret", "s-99")
            .PushHidden("hidden_stack", 10, 20);

        var snapshot = context.Dehydrate();
        Assert.True(dehydratedHookRan);
        Assert.False(snapshot.IsEmpty);

        // Dehydrating callback must NOT mutate live context.
        Assert.True(context.Has("transient"));
        Assert.False(context.Has("dehydrated_tag"));

        // Full JSON round-trip
        var json = JsonSerializer.Serialize(snapshot);
        var roundTripped = JsonSerializer.Deserialize<ContextSnapshot>(json)!;

        var target = new ContextRepository();
        target.Hydrated(c =>
        {
            hydratedHookRan = true;
            c.Add("hydrated_tag", "yes");
        });
        target.Hydrate(roundTripped);

        Assert.True(hydratedHookRan);
        Assert.Equal("alice", target.Get<string>("name"));
        Assert.Equal(5, target.Get<int>("count"));
        Assert.Equal(1.25d, target.Get<double>("ratio"));
        Assert.True(target.Get<bool>("active"));
        Assert.False(target.Get<bool>("disabled"));
        Assert.True(target.Has("empty_val"));
        Assert.Null(target.Get("empty_val"));
        Assert.False(target.Has("transient"));
        Assert.Equal("yes", target.Get("dehydrated_tag"));
        Assert.Equal("yes", target.Get("hydrated_tag"));
        Assert.Equal(new SampleRecord("beta", 9), target.Get<SampleRecord>("meta"));
        Assert.True(target.StackContains("breadcrumbs", "a"));
        Assert.Equal("b", target.Pop("breadcrumbs"));
        Assert.Equal("s-99", target.GetHidden<string>("tenant_secret"));
        Assert.True(target.HiddenStackContains("hidden_stack", 10));
        Assert.Equal(20L, target.PopHidden("hidden_stack"));

        // Hydrate(null) flushes without throwing
        target.Hydrate(null);
        Assert.True(target.IsEmpty());
        Assert.True(target.IsHiddenEmpty());

        // Dehydrating hook that clears everything produces Empty snapshot
        var clearing = new ContextRepository();
        clearing.Add("temp", "x");
        clearing.Dehydrating(c => c.Flush());
        Assert.True(clearing.Dehydrate().IsEmpty);

        // Provider registration & telemetry
        var services = new ServiceCollection();
        new ContextServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        var resolved1 = provider.GetRequiredService<IContextRepository>();
        var resolved2 = provider.GetRequiredService<IContextRepository>();
        Assert.Same(resolved1, resolved2);
        Assert.Throws<ArgumentNullException>(() => new ContextServiceProvider().Register(null!));

        Assert.Contains("context.dehydrates", metrics);
        Assert.Contains("context.hydrates", metrics);
        _ = resolved1.ScopeAsync(() => Task.CompletedTask);
        Assert.Contains("context.scope", spans);
    }

    [Fact]
    public void DehydrateHydrateRoundTripsTypedDictionariesAndByteArrays()
    {
        var context = new ContextRepository();
        context
            .Add("empty_map", new Dictionary<string, string>())
            .Add("scores", new Dictionary<string, int> { ["alice"] = 3, ["bob"] = 7 })
            .Add("blob", new byte[] { 1, 2, 3 })
            .Add("empty_blob", Array.Empty<byte>())
            .Add("records", new Dictionary<string, SampleRecord> { ["first"] = new("gamma", 2) })
            .Add("numbered", new System.Collections.Hashtable { [1] = "one" })
            .Add("read_only_empty", new ReadOnlyOnlyDictionary(new Dictionary<string, int>()))
            .Add("read_only", new ReadOnlyOnlyDictionary(new Dictionary<string, int> { ["x"] = 1 }))
            .Add("set", new HashSet<string>(StringComparer.Ordinal) { "a" })
            .Add("empty_set", new HashSet<string>(StringComparer.Ordinal))
            .Add("nested", new List<object?> { new Dictionary<string, string>(), new byte[] { 255 } });

        var snapshot = context.Dehydrate();
        Assert.Equal(JsonValueKind.Object, snapshot.Data["empty_map"].ValueKind);
        Assert.Equal("{}", snapshot.Data["empty_map"].GetRawText());
        Assert.Equal("{\"alice\":3,\"bob\":7}", snapshot.Data["scores"].GetRawText());
        Assert.Equal("\"AQID\"", snapshot.Data["blob"].GetRawText());
        Assert.Equal("\"\"", snapshot.Data["empty_blob"].GetRawText());
        Assert.Equal(JsonValueKind.Object, snapshot.Data["records"].ValueKind);
        Assert.Equal(JsonValueKind.Object, snapshot.Data["numbered"].ValueKind);
        Assert.Equal("{}", snapshot.Data["read_only_empty"].GetRawText());
        Assert.Equal("{\"x\":1}", snapshot.Data["read_only"].GetRawText());
        Assert.Equal("[\"a\"]", snapshot.Data["set"].GetRawText());
        Assert.Equal("[]", snapshot.Data["empty_set"].GetRawText());
        Assert.Equal("[{},\"/w==\"]", snapshot.Data["nested"].GetRawText());

        var json = JsonSerializer.Serialize(snapshot);
        var target = new ContextRepository();
        target.Hydrate(JsonSerializer.Deserialize<ContextSnapshot>(json));

        Assert.Empty(target.Get<Dictionary<string, string>>("empty_map")!);
        Assert.Equal(new Dictionary<string, int> { ["alice"] = 3, ["bob"] = 7 }, target.Get<Dictionary<string, int>>("scores"));
        Assert.Equal(new byte[] { 1, 2, 3 }, target.Get<byte[]>("blob"));
        Assert.Empty(target.Get<byte[]>("empty_blob")!);
        Assert.Equal(new SampleRecord("gamma", 2), target.Get<Dictionary<string, SampleRecord>>("records")!["first"]);
        Assert.Equal("one", target.Get<Dictionary<string, string>>("numbered")!["1"]);
        Assert.Empty(target.Get<Dictionary<string, int>>("read_only_empty")!);
        Assert.Equal(1, target.Get<Dictionary<string, int>>("read_only")!["x"]);
        Assert.Equal(["a"], target.Get<string[]>("set"));
        Assert.Empty(target.Get<string[]>("empty_set")!);
    }

    private sealed record SampleRecord(string Label, int Priority);
}
