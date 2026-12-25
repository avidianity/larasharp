using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Moves tenants between two cells while their tasks are due, with two schedulers in each cell that stop and fail at random points.</summary>
[Trait("Category", "Integration")]
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The seed makes a failed run repeatable.")]
public sealed class CellScheduleRaceTests
{
    private const int Rounds = 12;
    private static readonly string[] Tenants = ["aa", "bb"];
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Whatever the schedulers do, each due task runs exactly once, and nothing stays in the tables.</summary>
    [DatabaseTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public Task EachTaskRunsOnceForEachTenantAndHour(int seed) => CellApp.RunInCellAsync(app =>
        CellScheduler.UseAsync(app, ["cell-a", "cell-a", "cell-b", "cell-b"], async schedulers =>
        {
            var random = new Random(seed);
            for (var round = 1; round <= Rounds; round++)
            {
                await MoveDuringTheHourAsync(app, schedulers, random, Start.AddHours(round)).ConfigureAwait(false);

                var expected = round.ToString(CultureInfo.InvariantCulture);
                foreach (var code in Tenants)
                {
                    var name = (await app.ExecuteAsync($"select database_name from framework.tenants where code = '{code}'").ConfigureAwait(false)).Single();
                    Assert.Equal([$"{code} report {expected}"], await CellApp.QueryAsync("select name, count(*) from items group by name", app.ServerOf(name)).ConfigureAwait(false));
                }

                Assert.Equal([(round * Tenants.Length).ToString(CultureInfo.InvariantCulture)], await app.ExecuteAsync("select count(*) from framework.jobs").ConfigureAwait(false));
                Assert.Empty(await app.ExecuteAsync("select task from framework.tenant_missed_tasks").ConfigureAwait(false));
                Assert.Empty(await app.ExecuteAsync("select key from framework.job_atomics where key like '%schedule-overlap%'").ConfigureAwait(false));
            }
        }));

    /// <summary>The last pass of each minute has no trouble, because a task that no scheduler reaches in its minute is lost without cells too.</summary>
    private static async Task MoveDuringTheHourAsync(CellApp app, CellScheduler[] schedulers, Random random, DateTimeOffset hour)
    {
        var target = random.Next(2) == 0 ? "cell-a" : "cell-b";
        Advance(schedulers, hour);
        await BeatAsync(schedulers.Where(_ => random.Next(2) == 0)).ConfigureAwait(false);
        foreach (var code in Tenants)
        {
            var source = (await app.ExecuteAsync($"select cells.name from framework.cells inner join framework.tenants on tenants.cell_id = cells.id where code = '{code}'").ConfigureAwait(false)).Single();
            if (source != target)
                await app.HoldAsync(code, target).ConfigureAwait(false);
        }

        await Task.WhenAll(schedulers.Select(scheduler => TroubleAsync(scheduler, random.Next(5), random.Next(1, 5), failures: 4))).ConfigureAwait(false);
        await RunAllAsync(schedulers).ConfigureAwait(false);

        foreach (var code in Tenants)
            await app.AssignAsync(code, target).ConfigureAwait(false);
        Advance(schedulers, hour.AddMinutes(1));
        await BeatAsync(schedulers.Where(_ => random.Next(2) == 0)).ConfigureAwait(false);
        // A store that fails when a task goes back loses the task, so only the list and the first take fail here.
        await Task.WhenAll(schedulers.Select(scheduler => TroubleAsync(scheduler, random.Next(5), random.Next(1, 7), failures: 2))).ConfigureAwait(false);
        await RunAllAsync(schedulers).ConfigureAwait(false);
    }

    private static Task TroubleAsync(CellScheduler scheduler, int kind, int call, int failures) => Task.Run(() => kind switch
    {
        0 => scheduler.RunAsync(),
        1 => scheduler.RunAsync("filter", call: 0, isFailure: false),
        2 => scheduler.RunAsync("hook", call: 0, isFailure: false),
        3 => scheduler.RunAsync(stopsIn: null, call, isFailure: false),
        _ => scheduler.RunAsync(stopsIn: null, 1 + (call % failures), isFailure: true),
    }, CellApp.Token);

    private static void Advance(CellScheduler[] schedulers, DateTimeOffset time)
    {
        foreach (var scheduler in schedulers)
            scheduler.MoveTo(time);
    }

    private static async Task BeatAsync(IEnumerable<CellScheduler> schedulers)
    {
        foreach (var scheduler in schedulers)
            await CellApp.BeatAsync(scheduler.Services).ConfigureAwait(false);
    }

    private static async Task RunAllAsync(CellScheduler[] schedulers)
    {
        await BeatAsync(schedulers).ConfigureAwait(false);
        foreach (var scheduler in schedulers)
            await scheduler.RunAsync().ConfigureAwait(false);
    }
}
