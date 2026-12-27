using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Scheduling;
using Larasharp.Tests.Support.Tenancy;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Schedules;

/// <summary>Holds tenants while their scheduled tasks are due.</summary>
[Trait("Category", "Integration")]
public sealed class TenantGateScheduleTests
{
    private const string Later = "tenant is held, so the task runs later";
    private readonly TenantGateModule gate = new();
    private readonly MemoryMissedTasks missed = new();

    [Fact]
    public Task MissedTaskIsDueInTheTimeZoneOfItsTenant() => RunAsync(async queue =>
    {
        await queue.Workspace.RunAsync("tenant:create", "manila", "--time-zone=Asia/Manila").ConfigureAwait(true);
        queue.Schedule().Write("night").DailyAt("03:00").PerTenant();
        await gate.HoldAsync(queue.Services, "aa", "bb", "manila").ConfigureAwait(true);

        Assert.Equal([$"manila:night:{Later}"], await RunAtAsync(queue, "2026-02-01T19:00Z").ConfigureAwait(true));
        await gate.OpenAsync(queue.Services, "aa", "manila").ConfigureAwait(true);
        Assert.Equal(["manila:night:ran"], await RunAtAsync(queue, "2026-02-01T19:07Z").ConfigureAwait(true));
        Assert.Empty(await RunAtAsync(queue, "2026-02-01T19:08Z").ConfigureAwait(true));

        Assert.Equal(["aa:night:ran", $"bb:night:{Later}"], await RunAtAsync(queue, "2026-02-02T03:00Z").ConfigureAwait(true));
        Assert.Equal(["manila night"], await queue.ItemsOfAsync("manila").ConfigureAwait(true));
    });

    [Fact]
    public Task MissedTaskWaitsForItsPreviousRun() => RunAsync(async queue =>
    {
        queue.Schedule().Write("report").Hourly().WithoutOverlapping().PerTenant();
        await gate.OpenAsync(queue.Services, "aa").ConfigureAwait(true);
        await queue.InTenantAsync("aa", scoped => scoped.Runtime.Atomics.LockAsync(
            scoped.Runtime.Isolate("schedule-overlap:report"), "running", TimeSpan.FromMinutes(90), TenancyWorkspace.Token)).ConfigureAwait(true);
        await gate.HoldAsync(queue.Services, "aa").ConfigureAwait(true);
        Assert.Equal([$"aa:report:{Later}"], await RunAtAsync(queue, "2026-01-01T01:00Z").ConfigureAwait(true));

        await gate.OpenAsync(queue.Services, "aa").ConfigureAwait(true);

        Assert.Equal(["aa:report:previous run still going"], await RunAtAsync(queue, "2026-01-01T01:01Z").ConfigureAwait(true));
        Assert.Empty(await queue.ItemsOfAsync("aa").ConfigureAwait(true));
        await queue.InTenantAsync("aa", scoped => scoped.Runtime.Atomics.UnlockAsync(
            scoped.Runtime.Isolate("schedule-overlap:report"), "running", TenancyWorkspace.Token)).ConfigureAwait(true);
        Assert.Equal(["aa:report:ran"], await RunAtAsync(queue, "2026-01-01T02:00Z").ConfigureAwait(true));
    });

    [Fact]
    public Task TaskIsCountedAndTheNextOneWaits() => RunAsync(async queue =>
    {
        queue.Schedule().Write("first", async code =>
        {
            await gate.HoldAsync(queue.Services, code).ConfigureAwait(false);
            Assert.True(await gate.IsBusyAsync(queue.Services, code).ConfigureAwait(false));
        }).PerTenant();
        queue.Schedule().Write("second").PerTenant();
        await gate.OpenAsync(queue.Services, "aa").ConfigureAwait(true);

        Assert.Equal(["aa:first:ran", $"aa:second:{Later}"], (await queue.RunScheduleAsync().ConfigureAwait(true)).Results());

        Assert.False(await gate.IsBusyAsync(queue.Services, "aa").ConfigureAwait(true));
    });

    [Fact]
    public Task TenantsOfOtherInstallationsAndPausedTenantsHaveNoTasks() => RunAsync(async queue =>
    {
        queue.Schedule().Write("report").PerTenant();
        await queue.Workspace.RunAsync("tenant:pause", "aa").ConfigureAwait(true);
        await gate.HoldAsync(queue.Services, "aa").ConfigureAwait(true);

        Assert.Empty(await queue.RunScheduleAsync().ConfigureAwait(true));

        Assert.Empty(missed.Stored);
    });

    private static async Task<string[]> RunAtAsync(TenantQueue queue, string time)
    {
        queue.MoveTo(DateTimeOffset.Parse(time, CultureInfo.InvariantCulture));
        return (await queue.RunScheduleAsync().ConfigureAwait(false)).Results();
    }

    private Task RunAsync(Func<TenantQueue, Task> test) => TenantQueue.RunAsync("sqlite", "sync", test, gate, missed);
}
