using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Events;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Records the tenant in which the worker reports each finished job.</summary>
internal sealed class TenantJobEvents(IServiceProvider services) : IQueueObserver
{
    /// <summary>Gets the code of the current tenant, which the logs must also have.</summary>
    internal static string Tenant(IServiceProvider services)
    {
        var tenant = services.GetRequiredService<ITenancy>().Current?.Code;
        return tenant == services.GetRequiredService<IContextRepository>().Get("tenant") as string ? tenant ?? "central" : "logs differ";
    }

    public Task OnJobProcessedAsync(JobProcessedEvent processed, CancellationToken cancellationToken) =>
        AddAsync("processed", processed.Payload.Job.Split('.')[^1]);

    public Task OnJobFailedAsync(JobFailedEvent failed, CancellationToken cancellationToken) =>
        AddAsync("reported", failed.Exception.Message);

    private Task AddAsync(string name, string value)
    {
        services.GetRequiredService<Journal>().Add($"{Tenant(services)}:{name} {value}");
        return Task.CompletedTask;
    }
}
