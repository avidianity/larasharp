using Larasharp.Framework.Database;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Schedules;

[Trait("Category", "Integration")]
public sealed class TenantScheduleTimeTests
{
    private static CancellationToken Token => TenancyWorkspace.Token;

    [Fact]
    public Task TaskFollowsTheLocalTimeOfEachTenant() => RunAsync(async queue =>
    {
        queue.Schedule().Write("night").DailyAt("03:00").PerTenant();
        queue.Schedule().Write("fixed").DailyAt("03:00").Timezone("Asia/Tokyo").PerTenant();
        queue.Schedule().Write("office").Hourly().Between("08:00", "09:00").PerTenant();

        Assert.Equal(["aa:night", "bb:night"], await DueAsync(queue, "2026-02-01T03:00Z").ConfigureAwait(false));
        Assert.Equal(["manila:night"], await DueAsync(queue, "2026-02-01T19:00Z").ConfigureAwait(false));
        Assert.Equal(["ny:night", "aa:office", "bb:office"], await DueAsync(queue, "2026-02-02T08:00Z").ConfigureAwait(false));
        Assert.Equal(["aa:fixed", "bb:fixed", "manila:fixed", "ny:fixed"], await DueAsync(queue, "2026-02-02T18:00Z").ConfigureAwait(false));
    });

    [Fact]
    public Task ClockChangeSkipsOrRepeatsOnlyTheTenantInThatZone() => RunAsync(async queue =>
    {
        queue.Schedule().Write("early").DailyAt("02:30").PerTenant();
        queue.Schedule().Write("repeat").DailyAt("01:30").PerTenant();

        // New York moves from 02:00 to 03:00 on 8 March and from 02:00 back to 01:00 on 1 November 2026.
        Assert.Empty(await DueAsync(queue, "2026-03-08T07:30Z").ConfigureAwait(false));
        Assert.Equal(["ny:repeat"], await DueAsync(queue, "2026-11-01T05:30Z").ConfigureAwait(false));
        Assert.Equal(["ny:repeat"], await DueAsync(queue, "2026-11-01T06:30Z").ConfigureAwait(false));
        Assert.Equal(["ny:early"], await DueAsync(queue, "2026-11-01T07:30Z").ConfigureAwait(false));
    });

    [Fact]
    public Task UnknownTimeZoneStopsOnlyItsTenant() => RunAsync(async queue =>
    {
        await queue.Services.GetRequiredService<ICentralDatabase>().Connection
            .ExecuteAsync($"update tenants set time_zone = 'Mars/Base' where code = 'bb'", Token).ConfigureAwait(false);
        queue.Schedule().Write("night").DailyAt("03:00").PerTenant();
        queue.MoveTo(DateTimeOffset.Parse("2026-02-01T03:00Z", System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(["aa:night:ran", "bb:night:dispatch failed"], (await queue.RunScheduleAsync().ConfigureAwait(false)).Results());
        Assert.NotNull(Assert.Single(await queue.Scheduler().ListAsync(sortByNext: true, displayTimeZone: null, Token).ConfigureAwait(false)).Next);
    });

    [Fact]
    public Task CommandsShowEveryTenant() => RunAsync(async queue =>
    {
        queue.Schedule().Write("night").DailyAt("03:00").WithoutOverlapping().Description("Nightly report").PerTenant();
        var scheduler = queue.Scheduler();
        Assert.Null(Assert.Single(scheduler.List()).Next);
        var output = new StringWriter();
        await using var lifetime = output.ConfigureAwait(false);
        Assert.Equal(0, await Framework.Console.Commands.ScheduleCommands.ListAsync(scheduler, true, null, output, output, Token).ConfigureAwait(false));
        Assert.Equal("0 3 * * *\tnight\t2026-01-01 03:00:00Z\teach tenant\tNightly report", output.ToString().TrimEnd());

        output.GetStringBuilder().Clear();
        Assert.Equal(0, await Framework.Console.Commands.ScheduleCommands.TestAsync(scheduler, null, output, output, Token).ConfigureAwait(false));
        Assert.Contains("Dispatched night for manila.", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("aa:night", queue.Journal.Entries);
    });

    [Fact]
    public Task ClearingLocksReachesPausedTenants() => RunAsync(async queue =>
    {
        queue.Schedule().Write("report").WithoutOverlapping().PerTenant();
        await queue.InTenantAsync("bb", scoped => scoped.Runtime.Atomics.LockAsync(
            scoped.Runtime.Isolate("schedule-overlap:report"), "crashed", TimeSpan.FromDays(1), Token)).ConfigureAwait(false);
        await queue.Workspace.RunAsync("tenant:pause", "bb").ConfigureAwait(false);

        Assert.Equal(["report"], await queue.Scheduler().ClearLocksAsync(Token).ConfigureAwait(false));
        await queue.Workspace.RunAsync("tenant:resume", "bb").ConfigureAwait(false);
        Assert.Contains("bb:report:ran", (await queue.RunScheduleAsync().ConfigureAwait(false)).Results());
    });

    [Fact]
    public Task CentralWorkIsRefused() => RunAsync(async queue =>
    {
        Assert.Throws<InvalidOperationException>(() => queue.Schedule().Command("queue:work").PerTenant());
        await TenancyWorkspace.InTenantAsync(queue.Services, "aa", async services =>
        {
            var scheduler = services.GetRequiredService<Scheduler>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.RunAsync(Token)).ConfigureAwait(false);
            await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.WorkAsync(Token)).ConfigureAwait(false);
            await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.TestAsync("report", Token)).ConfigureAwait(false);
            await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.ClearLocksAsync(Token)).ConfigureAwait(false);
        }).ConfigureAwait(false);
    });

    private static Task RunAsync(Func<TenantQueue, Task> test) => TenantQueue.RunAsync("sqlite", "sync", async queue =>
    {
        await queue.Workspace.RunAsync("tenant:create", "manila", "--time-zone=Asia/Manila").ConfigureAwait(false);
        await queue.Workspace.RunAsync("tenant:create", "ny", "--time-zone=America/New_York").ConfigureAwait(false);
        await test(queue).ConfigureAwait(false);
    });

    private static async Task<string[]> DueAsync(TenantQueue queue, string time)
    {
        queue.MoveTo(DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture));
        var runs = await queue.RunScheduleAsync().ConfigureAwait(false);
        return [.. runs.Where(static run => run.Dispatched).OrderBy(static run => run.Name, StringComparer.Ordinal).ThenBy(static run => run.Scope, StringComparer.Ordinal).Select(static run => $"{run.Scope}:{run.Name}")];
    }
}
