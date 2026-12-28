using Larasharp.Tests.Support.Queue;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Redis;
using Xunit;

namespace Larasharp.Tests.Unit;

public sealed class PackageBoundaryTests
{
    [Fact]
    public void RedisOptionsHideCredentials() =>
        Assert.DoesNotContain("sensitive", new RedisConnectionOptions("main", "host,password=sensitive").ToString(), StringComparison.Ordinal);

    [Fact]
    public void AttemptsRoundTripWithFixedSerializerSettings()
    {
        Assert.Throws<InvalidOperationException>(() => PayloadJson.Options.PropertyNamingPolicy = null);
        var payload = new JobPayload { Id = Guid.Empty, Job = "job", Data = "{}", Attempts = 2 };
        var json = PayloadJson.Write(payload);
        Assert.Contains("\"attempts\":2", json, StringComparison.Ordinal);
        Assert.Equal(2, PayloadJson.Read(json).Attempts);
    }

    [Fact]
    public void ProcessMemoryCannotClaimSharedReach()
    {
        Assert.Null(typeof(MemoryAtomicStore).GetMethod("ForTests"));
        Assert.Equal(Framework.Foundation.Contracts.StoreReach.Process, new MemoryAtomicStore(TimeProvider.System).Reach);
        Assert.Equal(Framework.Foundation.Contracts.StoreReach.Everywhere, new Framework.Testing.SharedAtomicStoreFake(TimeProvider.System).Reach);
    }

    [Fact]
    public void DisplayFiltersCannotChangeTheHost()
    {
        var store = new SettingsStore(new Dictionary<string, string>(StringComparer.Ordinal));
        store.Freeze();
        string[] sections = ["cache"];
        var view = store.ForDisplay(null, sections);
        sections[0] = "database";
        Assert.True(view.Includes("cache"));
        Assert.False(view.Includes("database"));
        Assert.True(store.Includes("database"));
        Assert.Null(typeof(SettingsStore).GetProperty("SelectSection"));
    }

    [Fact]
    public async Task ScopeRequiresRestoration()
    {
        Assert.False(typeof(IsolationFlow).GetProperty("Current")!.CanWrite);
        using var outer = IsolationFlow.Enter("outer");
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using var inner = IsolationFlow.Enter(null);
            await Task.Yield();
            Assert.Null(IsolationFlow.Current);
            throw new InvalidOperationException();
        });
        Assert.Equal("outer", IsolationFlow.Current);
    }

    [Fact]
    public Task ScheduledWorkUsesItsOwnManager() => Harness.RunAsync(Harness.Memory, harness =>
    {
        var first = harness.Manager();
        var second = harness.Manager();
        return first.ScheduledJobs.RunAsync(manager =>
        {
            Assert.Same(first, manager);
            Assert.NotSame(second, manager);
            return Task.CompletedTask;
        });
    });

    [Fact]
    public void DispatchCannotRunAnotherManager() =>
        Assert.Null(typeof(IPackageJobs).GetMethod("RunAsync"));
}
