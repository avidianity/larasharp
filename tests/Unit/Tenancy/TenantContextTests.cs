using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

public sealed class TenantContextTests : IAsyncDisposable
{
    private static readonly Tenant A = TenancyServices.NewTenant("aa");
    private static readonly Tenant B = TenancyServices.NewTenant("bb");
    private readonly ServiceProvider services = TenancyServices.Build();

    private ITenancy Tenancy => services.GetRequiredService<ITenancy>();

    private IContextRepository Context => services.GetRequiredService<IContextRepository>();

    [Fact]
    public async Task AnotherTenantStartsWithAnEmptyContext()
    {
        await Tenancy.RunAsync(A, async _ =>
        {
            AddSecrets("aa");
            await Tenancy.RunAsync(B, async _ =>
            {
                await AssertOnlyAsync("bb").ConfigureAwait(false);
                AddSecrets("bb");
                await Tenancy.RunAsync(A, _ => AssertOnlyAsync("aa")).ConfigureAwait(false);
                AssertSecrets("bb");
            }).ConfigureAwait(false);
            AssertSecrets("aa");
        });
        Assert.Empty(Context.All());
        Assert.Empty(Context.AllHidden());
    }

    [Fact]
    public async Task CentralWorkStartsWithAnEmptyContextInBothDirections()
    {
        AddSecrets(null);
        await Tenancy.RunAsync(A, async _ =>
        {
            await AssertOnlyAsync("aa").ConfigureAwait(false);
            AddSecrets("aa");
            await Tenancy.RunCentralAsync(_ => AssertOnlyAsync(null)).ConfigureAwait(false);
            AssertSecrets("aa");
        });
        AssertSecrets(null);
        await Tenancy.RunCentralAsync(_ =>
        {
            AssertSecrets(null);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task TheSameTenantKeepsTheContext()
    {
        await Tenancy.RunAsync(A, async _ =>
        {
            AddSecrets("aa");
            await Tenancy.RunAsync(A with { Name = "Renamed" }, _ =>
            {
                AssertSecrets("aa");
                Context.Add("inner", 1);
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            AssertSecrets("aa");
            Assert.False(Context.Has("inner"));
        });
    }

    [Fact]
    public async Task OnlyTheNeutralKeysCrossTenants()
    {
        await Tenancy.RunAsync(A, async _ =>
        {
            Context.Add("request_id", "r1").Add("trace_id", "t1").AddHidden("request_id", "hidden").Add("customer", "customer-of-aa");
            await Tenancy.RunAsync(B, _ =>
            {
                Assert.Equal(["request_id", "tenant", "trace_id"], Context.All().Keys.Order(StringComparer.Ordinal));
                Assert.Equal("r1", Context.Get("request_id"));
                Assert.Empty(Context.AllHidden());
                return Task.CompletedTask;
            }).ConfigureAwait(false);
        });
    }

    [Fact]
    public async Task CapturedWorkDoesNotSeeTheContextOfTheFlowThatRunsIt()
    {
        var isolation = services.GetRequiredService<IIsolationScope>();
        Func<Func<Task>, Task>? enter = null;
        await Tenancy.RunAsync(A, _ =>
        {
            enter = isolation.Capture();
            return Task.CompletedTask;
        });
        await Tenancy.RunAsync(B, async _ =>
        {
            AddSecrets("bb");
            await enter!(() => AssertOnlyAsync("aa")).ConfigureAwait(false);
            AssertSecrets("bb");
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TraceContinuesWithoutTheBaggageOfTheOtherTenant(bool traced)
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => traced && source.Name == TenancyTelemetry.SourceName,
            Sample = static (ref _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        using var request = new Activity("request");
        request.Start();
        await Tenancy.RunAsync(A, async _ =>
        {
            using var work = new Activity("work");
            work.AddBaggage("iban", "iban-of-aa").Start();
            await Tenancy.RunAsync(A, _ => AssertBaggageAsync("iban-of-aa", work)).ConfigureAwait(false);
            await Tenancy.RunAsync(B, _ => AssertBaggageAsync(null, work)).ConfigureAwait(false);
            await Tenancy.RunCentralAsync(_ => AssertBaggageAsync(null, work)).ConfigureAwait(false);
            Assert.Same(work, Activity.Current);
        });
        Assert.Same(request, Activity.Current);
    }

    [Fact]
    public async Task BaggageAndTagsOfAnotherTenantDoNotReturn()
    {
        using var listener = new ActivityListener
        {
            // A listener counts for the whole process, and other tests check which sources somebody listens to.
            ShouldListenTo = static source => source.Name == TenancyTelemetry.SourceName,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        using var request = new Activity("request");
        request.Start();
        await Tenancy.RunAsync(A, async _ =>
        {
            var work = Activity.Current;
            await Tenancy.RunAsync(B, _ => MarkAsync()).ConfigureAwait(false);
            await Tenancy.RunCentralAsync(_ => MarkAsync()).ConfigureAwait(false);
            Assert.Same(work, Activity.Current);
            AssertUnmarked(work);
        });
        AssertUnmarked(request);

        static Task MarkAsync()
        {
            Activity.Current!.AddBaggage("iban", "iban-of-bb").SetTag("customer", "bb");
            return Task.CompletedTask;
        }

        static void AssertUnmarked(Activity? activity)
        {
            Assert.Empty(activity!.Baggage);
            Assert.DoesNotContain(activity.TagObjects, static t => t.Key == "customer");
        }
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();

    private static Task AssertBaggageAsync(string? iban, Activity work)
    {
        using var inner = new Activity("inner");
        inner.Start();
        Assert.Equal(iban, inner.GetBaggageItem("iban"));
        Assert.Equal(work.TraceId, inner.TraceId);
        return Task.CompletedTask;
    }

    private void AddSecrets(string? code) => Context.Add("customer", "customer-of-" + code).AddHidden("iban", "iban-of-" + code);

    private void AssertSecrets(string? code)
    {
        Assert.Equal("customer-of-" + code, Context.Get("customer"));
        Assert.Equal("iban-of-" + code, Context.GetHidden("iban"));
        Assert.Equal(code, Context.Get("tenant"));
    }

    private Task AssertOnlyAsync(string? code)
    {
        Assert.Equal(code is null ? "{}" : $$"""{"tenant":"{{code}}"}""", JsonSerializer.Serialize(Context.Dehydrate().Data));
        Assert.Empty(Context.Dehydrate().Hidden);
        return Task.CompletedTask;
    }
}
