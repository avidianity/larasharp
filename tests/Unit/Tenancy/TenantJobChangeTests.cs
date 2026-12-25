using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Resolvers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Changes stored jobs of a tenant from central work.</summary>
public sealed class TenantJobChangeTests : IDisposable
{
    private static readonly Tenant Known = TenancyServices.NewTenant("aa");

    private readonly CountingTenantStore store = new(static key => Task.FromResult(key == Known.Id.ToString("D") ? Known : null));
    private readonly ServiceProvider services = TenancyServices.Build();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => services.Dispose();

    [Fact]
    public async Task ApplicationWithOneInstallationLooksUpNoTenant()
    {
        Assert.Null(await ChangeAsync(services.GetRequiredService<ITenantGate>(), Known.Id.ToString("D")));

        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task OnlyJobsOfAKnownTenantNeedTheGate()
    {
        var gate = new AssignedTenantGate();

        Assert.Null(await ChangeAsync(gate, null));
        Assert.Null(await ChangeAsync(gate, "not an id"));
        Assert.Null(await ChangeAsync(gate, Guid.NewGuid().ToString("D")));
        Assert.IsType<TenantUnavailableException>(await ChangeAsync(gate, Known.Id.ToString("D")));
    }

    /// <summary>Returns the refusal, and checks that the change ran only without one.</summary>
    private async Task<Exception?> ChangeAsync(ITenantGate gate, string? scope)
    {
        var lookup = new TenantLookup(store, new TenancyOptions(), TimeProvider.System);
        IJobIsolation jobs = new TenantJobs(
            services.GetRequiredService<TenancyManager>(), new TenantVisits(gate), lookup, NullLogger<TenantJobs>.Instance);
        var ran = false;
        var refusal = await jobs.TryChangeAsync(scope, () => Task.FromResult(ran = true), Token).ConfigureAwait(false);
        Assert.Equal(refusal is null, ran);
        return refusal;
    }
}
