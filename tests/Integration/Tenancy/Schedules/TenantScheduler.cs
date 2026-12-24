using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Queue;
using Larasharp.Tests.Support.Tenancy;

namespace Larasharp.Tests.Integration.Tenancy.Schedules;

/// <summary>Runs scheduled tasks that write the tenant they run in to a journal and to the database of the tenant.</summary>
internal static class TenantScheduler
{
    internal static Schedule Schedule(this TenantQueue queue) => queue.Services.GetRequiredService<Schedule>();

    internal static Scheduler Scheduler(this TenantQueue queue) => queue.Services.GetRequiredService<Scheduler>();

    internal static Task<IReadOnlyList<ScheduleRun>> RunScheduleAsync(this TenantQueue queue) => queue.Scheduler().RunAsync(TenancyWorkspace.Token);

    /// <summary>Moves the clock to a time in UTC.</summary>
    internal static void MoveTo(this TenantQueue queue, DateTimeOffset time) => queue.Clock.Advance(time - queue.Clock.GetUtcNow());

    internal static ScheduledJob Write(this Schedule schedule, string name, Func<string, Task>? then = null) =>
        schedule.Call(name, async (services, token) =>
        {
            var code = services!.GetRequiredService<ITenancy>().Required.Code;
            services!.GetRequiredService<Journal>().Add($"{code}:{name}");
            await services!.GetRequiredService<IDatabaseConnection>()
                .ExecuteAsync($"insert into items (id, name) values ({Guid.NewGuid().ToString()}, {code + " " + name})", token).ConfigureAwait(false);
            if (then is not null)
                await then(code).ConfigureAwait(false);
        });

    internal static string[] Results(this IEnumerable<ScheduleRun> runs) =>
        [.. runs.Select(static run => $"{run.Scope}:{run.Name}:{(run.Dispatched ? "ran" : run.Reason)}").Order(StringComparer.Ordinal)];
}
