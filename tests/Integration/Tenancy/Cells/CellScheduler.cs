using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Integration.Tenancy.Schedules;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>One scheduler process of a cell, which can stop or fail at any point before a task starts.</summary>
internal sealed class CellScheduler(TenantQueue queue, UnreliableMissedTasks store)
{
    private Func<Task> stop = static () => Task.CompletedTask;
    private string? stopsIn;

    internal IServiceProvider Services => queue.Services;

    /// <summary>Starts one process for each name, and runs the test while all of them work.</summary>
    internal static async Task UseAsync(CellApp app, string[] cells, Func<CellScheduler[], Task> test)
    {
        await StartAsync([]).ConfigureAwait(false);

        Task StartAsync(CellScheduler[] started)
        {
            if (started.Length == cells.Length)
                return test(started);
            var store = new UnreliableMissedTasks();
            return app.UseQueueAsync(cells[started.Length], queue =>
            {
                var scheduler = new CellScheduler(queue, store);
                scheduler.Define();
                return StartAsync([.. started, scheduler]);
            }, store);
        }
    }

    internal void MoveTo(DateTimeOffset time) => queue.MoveTo(time);

    /// <summary>Runs one pass without trouble.</summary>
    internal Task RunAsync() => RunAsync(stopsIn: null, call: 0, isFailure: false);

    /// <summary>Runs one pass that a stop signal ends in a filter or hook, or before a call of the store. Instead of a stop, that call can fail.</summary>
    internal async Task RunAsync(string? stopsIn, int call, bool isFailure)
    {
        using var current = new CancellationTokenSource();
        stop = current.CancelAsync;
        this.stopsIn = stopsIn;
        store.Expect(call, isFailure ? static () => throw new IOException("The store failed.") : current.Cancel);
        try
        {
            await queue.Scheduler().RunAsync(current.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested)
        {
            // The process stopped.
        }
    }

    private void Define()
    {
        var schedule = queue.Schedule();
        ScheduledJob[] tasks = [schedule.Write("report").WithoutOverlapping(), schedule.Job(static () => new TenantJob { Name = "mail" })];
        foreach (var task in tasks)
        {
            task.Hourly().PerTenant()
                .When(async (_, _) =>
                {
                    await StopInAsync("filter").ConfigureAwait(false);
                    return true;
                })
                .Before((_, _) => StopInAsync("hook"));
        }
    }

    private Task StopInAsync(string moment) => stopsIn == moment ? stop() : Task.CompletedTask;
}
