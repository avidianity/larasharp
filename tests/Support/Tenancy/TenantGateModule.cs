using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Gives an application a gate that the test opens and closes for each tenant. All tenants are open until the first change.</summary>
internal sealed class TenantGateModule : IServiceProviderModule, ITenantGate
{
    private Dictionary<Guid, TenantAssignment>? assignments;

    internal AssignedTenantGate Gate { get; } = new();

    public void Register(IServiceCollection services) => services.AddSingleton<ITenantGate>(this);

    public TenantAccess Check(Tenant tenant) => assignments is null ? TenantAccess.Open : Gate.Check(tenant);

    public IDisposable? TryEnter(Tenant tenant) => assignments is null ? new MemoryStream() : Gate.TryEnter(tenant);

    internal Task OpenAsync(IServiceProvider services, params string[] codes) => AssignAsync(services, codes, isHeld: false);

    internal Task HoldAsync(IServiceProvider services, params string[] codes) => AssignAsync(services, codes, isHeld: true);

    /// <summary>Gives a tenant to another installation.</summary>
    internal async Task MoveAwayAsync(IServiceProvider services, string code)
    {
        assignments!.Remove((await FindAsync(services, code).ConfigureAwait(false)).Id);
        Publish();
    }

    internal async Task<bool> IsBusyAsync(IServiceProvider services, string code) =>
        Gate.Busy.Contains((await FindAsync(services, code).ConfigureAwait(false)).Id);

    internal static async Task<Tenant> FindAsync(IServiceProvider services, string code) =>
        (await services.GetRequiredService<ITenantStore>().FindByCodeAsync(code, TenancyWorkspace.Token).ConfigureAwait(false))!;

    private async Task AssignAsync(IServiceProvider services, string[] codes, bool isHeld)
    {
        assignments ??= [];
        foreach (var code in codes)
        {
            var tenant = await FindAsync(services, code).ConfigureAwait(false);
            assignments[tenant.Id] = new TenantAssignment(tenant.DatabaseName, isHeld);
        }

        Publish();
    }

    private void Publish() => Gate.Replace(new Dictionary<Guid, TenantAssignment>(assignments!));
}
