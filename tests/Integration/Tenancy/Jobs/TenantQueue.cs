using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.Queue;
using Larasharp.Tests.Support.Tenancy;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>An application with tenants <c>aa</c> and <c>bb</c>, one queue, and a clock that the test moves.</summary>
internal sealed class TenantQueue : IServiceProviderModule
{
    private IServiceProvider? services;

    internal required TenancyWorkspace Workspace { get; init; }

    internal ManualTime Clock { get; } = new();

    internal async Task AdvanceAsync(TimeSpan elapsed)
    {
        Clock.Advance(elapsed);
        if (Queue.Connection(null).Driver is Larasharp.Framework.Queue.Drivers.DatabaseQueueDriver)
        {
            var source = Services.GetRequiredService<IDatabaseManager>().CentralConnection().WriteSource;
            await Harness.AgeAsync(source, elapsed).ConfigureAwait(false);
        }
    }

    internal Journal Journal { get; } = new();

    internal IServiceProvider Services => services!;

    internal QueueManager Queue => Services.GetRequiredService<QueueManager>();

    internal static Task RunAsync(string database, string connection, Func<TenantQueue, Task> test, params IServiceProviderModule[] modules) =>
        TenancyDrivers.RunAsync(
            database,
            async workspace =>
            {
                await workspace.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
                await UseAsync(workspace, test).ConfigureAwait(false);
            },
            EnvironmentOf(connection),
            modules);

    /// <summary>Starts one process of an application that exists already.</summary>
    internal static Task UseAsync(TenancyWorkspace workspace, Func<TenantQueue, Task> test, params IServiceProviderModule[] modules)
    {
        var queue = new TenantQueue { Workspace = workspace };
        return workspace.UseAsync(
            async provider =>
            {
                queue.services = provider;
                await test(queue).ConfigureAwait(false);
            },
            [queue, .. modules]);
    }

    internal static string EnvironmentOf(string connection) =>
        $"QUEUE_CONNECTION={connection}\nAPP_NAME=t{Guid.NewGuid():N}\nMAIL_MAILER=log\nJWT_SECRET={new string('k', 48)}"
        + (connection == "redis" ? "\nREDIS_CONNECTION=" + Environment.GetEnvironmentVariable("DRIVER_REDIS") : null);

    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var registry = (JobRegistry)services.Last(static service => service.ServiceType == typeof(JobRegistry)).ImplementationInstance!;
        registry.Add(typeof(TenantJob), typeof(StubbornJob), typeof(ContextJob), typeof(LinkJob), typeof(TenantListener), typeof(TenantEvent), typeof(TenantNotice));
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton(Journal);
        services.AddSingleton<IQueueObserver>(static provider => new TenantJobEvents(provider));
        services.AddScoped(static provider => new TenantListener(provider, provider.GetRequiredService<IDatabaseConnection>()));
    }

    internal Task InTenantAsync(string code, Func<QueueManager, Task> action) =>
        TenancyWorkspace.InTenantAsync(Services, code, provider => action(provider.GetRequiredService<QueueManager>()));

    internal Task DispatchAsync(string code, params TenantJob[] jobs) => InTenantAsync(code, async queue =>
    {
        foreach (var job in jobs)
            await queue.DispatchAsync(job, TenancyWorkspace.Token).ConfigureAwait(false);
    });

    internal Task<JobOutcome> WorkAsync() => new Worker(Queue, new WorkerOptions()).RunNextAsync(TenancyWorkspace.Token);

    internal async Task DrainAsync()
    {
        while (await WorkAsync().ConfigureAwait(false) != JobOutcome.None)
        {
        }
    }

    /// <summary>Gets what happened in a tenant, in alphabetical order.</summary>
    internal string[] EntriesOf(string code) =>
        [.. Journal.Entries.Where(entry => entry.StartsWith(code + ":", StringComparison.Ordinal)).Select(entry => entry[(code.Length + 1)..]).Order(StringComparer.Ordinal)];

    internal async Task<string[]> ItemsOfAsync(string code)
    {
        IReadOnlyList<string> names = [];
        await TenancyWorkspace.InTenantAsync(Services, code, async provider =>
            names = await provider.GetRequiredService<IDatabaseConnection>()
                .QueryAsync($"select name from items order by name", static row => row.GetString(0), TenancyWorkspace.Token).ConfigureAwait(false)).ConfigureAwait(false);
        return [.. names];
    }
}
