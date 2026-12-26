using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Queue;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.Data.Sqlite;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Schedules;

/// <summary>Breaks one part of a pass over all tenants, and checks that the pass goes on for the other ones.</summary>
[Trait("Category", "Integration")]
public sealed class TenantScheduleFailureTests
{
    private static CancellationToken Token => TenancyWorkspace.Token;

    /// <summary>The list of the tenants is the first use of the central database in this process.</summary>
    [Fact]
    public Task PassWaitsForALockedCentralDatabase() => TenantQueue.RunAsync("sqlite", "sync", async queue =>
    {
        queue.Schedule().Write("report").PerTenant();
        using var holder = new SqliteConnection($"Data Source={queue.Workspace.PathOf("central.sqlite")};Pooling=False");
        await holder.OpenAsync(Token).ConfigureAwait(false);
        await ExecuteAsync(holder, "pragma locking_mode = exclusive").ConfigureAwait(false);
        await ExecuteAsync(holder, "begin exclusive").ConfigureAwait(false);

        var pass = Task.Run(queue.RunScheduleAsync, Token);
        await Task.WhenAny(pass, Task.Delay(TimeSpan.FromSeconds(2.5), Token)).ConfigureAwait(false);
        Assert.False(pass.IsCompleted);
        await holder.CloseAsync().ConfigureAwait(false);

        Assert.Equal(["aa:report:ran", "bb:report:ran"], (await pass.ConfigureAwait(false)).Results());
    });

    [DatabaseTheory, EveryDatabase]
    public Task TenantWithoutADatabaseFailsAlone(string driver) => TenantQueue.RunAsync(driver, "sync", async queue =>
    {
        queue.Schedule().Write("first", code => code == "aa" ? DropAsync(queue, code) : Task.CompletedTask).PerTenant();
        queue.Schedule().Write("second").PerTenant();

        Assert.Equal(
            ["aa:first:ran", $"aa:second:{Scheduler.FailedReason}", "bb:first:ran", "bb:second:ran"],
            (await queue.RunScheduleAsync().ConfigureAwait(false)).Results());
        Assert.Equal(["bb first", "bb second"], await queue.ItemsOfAsync("bb").ConfigureAwait(false));
    });

    [Fact]
    public Task TenantWhoseLockTimesOutFailsAlone()
    {
        var atomics = new BrokenLocks();
        return TenantQueue.RunAsync(
            "sqlite",
            "sync",
            async queue =>
            {
                atomics.Prefix = IsolationKey.Scope("", TenancyManager.ScopeOf(await TenantGateModule.FindAsync(queue.Services, "aa").ConfigureAwait(false)));
                queue.Schedule().Write("report").PerTenant().WithoutOverlapping();
                queue.Schedule().Write("free").PerTenant();

                Assert.Equal(
                    ["aa:free:ran", $"aa:report:{Scheduler.FailedReason}", "bb:free:ran", "bb:report:ran"],
                    (await queue.RunScheduleAsync().ConfigureAwait(false)).Results());
            },
            atomics);
    }

    private static Task DropAsync(TenantQueue queue, string code)
    {
        var database = queue.Workspace.DatabaseName(code);
        if (queue.Workspace.Driver == "pgsql")
        {
            return queue.Workspace.UseAsync(services => services.GetRequiredService<IDatabaseManager>().CentralConnection()
                .ExecuteAsync(SqlQuery.Raw($"drop database {database} with (force)"), Token));
        }

        foreach (var file in Directory.GetFiles(queue.Workspace.Root, database + ".sqlite*", SearchOption.AllDirectories))
            File.Delete(file);
        return Task.CompletedTask;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Every caller passes a constant.
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(Token).ConfigureAwait(false);
    }

    /// <summary>Redis does not answer in time for the locks of one tenant.</summary>
    private sealed class BrokenLocks : IServiceProviderModule
    {
        internal string? Prefix { get; set; }

        public void Register(IServiceCollection services) => services.AddSingleton<IAtomicStore>(new DelegatingAtomicStore(new MemoryAtomicStore(TimeProvider.System))
        {
            OnLock = key => Prefix is not null && key.Contains(Prefix, StringComparison.Ordinal)
                ? throw new RedisTimeoutException(CommandFlags.None, "Timeout performing SET", CommandStatus.Sent)
                : Task.CompletedTask,
        });
    }
}
