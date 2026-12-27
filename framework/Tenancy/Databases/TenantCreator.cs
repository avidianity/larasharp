using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Creates a tenant step by step. A stopped run continues when it starts again, and only one run is active at a time.</summary>
internal sealed class TenantCreator(
    IDatabaseManager manager, TenantStore store, TenantDatabases databases, TenantHostnames hostnames, TenancyOptions options,
    TenantVisits visits, TimeProvider time)
{
    internal async Task<Tenant> CreateAsync(NewTenant draft, Action<string> report, CancellationToken cancellationToken)
    {
        databases.EnsureSupported();
        if (!Tenant.IsValidCode(draft.Code))
            throw new TenancyException("A tenant code has 2 to 31 lowercase letters, digits, or dashes, and starts with a letter.");
        if (draft.TimeZone is { } zone && !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
            throw new TenancyException($"'{zone}' is not a known time zone.");
        List<string> checkedHostnames = [];
        foreach (var hostname in draft.Hostnames)
            checkedHostnames.Add(await hostnames.CheckAsync(draft.Code, hostname, cancellationToken).ConfigureAwait(false));
        draft = draft with { Hostnames = checkedHostnames };

        Tenant? tenant = null;
        var central = manager.CentralConnection();
        await central.Driver.Migrations.WithSessionLockAsync(central, async token =>
            tenant = await RunStepsAsync(draft, report, token).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return tenant!;
    }

    private async Task<Tenant> RunStepsAsync(NewTenant draft, Action<string> report, CancellationToken cancellationToken)
    {
        var tenant = await StartAsync(draft, report, cancellationToken).ConfigureAwait(false);
        tenant = tenant with { Hostname = tenant.Hostname ?? (draft.Hostnames is [var first, ..] ? first : null) };
        // The steps change central tables too, so they are one visit.
        if (!await visits.TryRunAsync(tenant, () => PrepareAsync(tenant, draft, report, cancellationToken)).ConfigureAwait(false))
            throw visits.Refusal(tenant);
        return tenant with { Status = TenantStatus.Active };
    }

    private async Task PrepareAsync(Tenant tenant, NewTenant draft, Action<string> report, CancellationToken cancellationToken)
    {
        await databases.CreateAsync(tenant, cancellationToken).ConfigureAwait(false);
        report($"Database '{tenant.DatabaseName}' is ready.");
        await databases.RunAsync(tenant, ["migrate"], cancellationToken).ConfigureAwait(false);
        report("Migrations are applied.");
        if (draft.Seed)
        {
            await databases.SeedOnceAsync(tenant, cancellationToken).ConfigureAwait(false);
            report("The database is seeded.");
        }

        foreach (var hostname in draft.Hostnames)
            report($"Hostname '{await hostnames.AddAsync(tenant, hostname, cancellationToken).ConfigureAwait(false)}' is added.");
        if (!await store.ChangeStatusAsync(tenant, TenantStatus.Active, cancellationToken).ConfigureAwait(false))
            throw new TenancyException($"Tenant '{tenant.Code}' changed during its creation. Run 'tenant:list' to see its status.");
    }

    private async Task<Tenant> StartAsync(NewTenant draft, Action<string> report, CancellationToken cancellationToken)
    {
        if (await store.FindByCodeAsync(draft.Code, cancellationToken).ConfigureAwait(false) is not { } existing)
        {
            var created = new Tenant(
                Guid.CreateVersion7(time.GetUtcNow()),
                Tenant.ValidateCode(draft.Code),
                draft.Name ?? draft.Code,
                draft.TimeZone ?? "UTC",
                TenantStatus.Provisioning,
                TenantDatabaseName.Validate(TenantDatabaseName.Build(options.DatabasePrefix, draft.Code)));
            if (visits.Check(created) == TenantAccess.Elsewhere)
                throw new TenancyException($"Tenant '{created.Code}' is not assigned to this installation. Create it with the tool that assigns tenants to installations, and then run this command again.");
            await store.AddAsync(created, cancellationToken).ConfigureAwait(false);
            report($"Tenant '{created.Code}' is registered.");
            return created;
        }

        if (existing.Status != TenantStatus.Provisioning)
            throw new TenancyException($"Tenant '{existing.Code}' already exists.");
        if ((draft.Name ?? existing.Name) != existing.Name || (draft.TimeZone ?? existing.TimeZone) != existing.TimeZone)
            throw new TenancyException($"Tenant '{existing.Code}' was started as '{existing.Name}' in time zone '{existing.TimeZone}'. Continue with the same values, or leave them out.");
        report($"Tenant '{existing.Code}' continues.");
        return existing;
    }
}
