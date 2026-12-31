using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Contracts;
using Microsoft.AspNetCore.Mvc;
using System.Text;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Stores data of a tenant correctly, and in each wrong way that a developer can choose.</summary>
internal sealed class LeakyController(IServiceProvider services, ITenancy tenancy, List<string> memory) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpPost("/correct/{value}")]
    public async Task<string> StoreCorrectly(string value, CancellationToken cancellationToken)
    {
        await InsertAsync(services, value, cancellationToken).ConfigureAwait(false);
        var cache = services.GetRequiredService<CacheStore>();
        await cache.PutAsync("latest", value, TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
        using var content = Text(value);
        await services.GetRequiredService<StorageDisk>().PutAsync("latest.txt", content, cancellationToken: cancellationToken).ConfigureAwait(false);
        await SendAsync(services, value, cancellationToken).ConfigureAwait(false);
        return await cache.GetAsync("latest", cancellationToken).ConfigureAwait(false) ?? "";
    }

    [HttpPost("/memory/{value}")]
    public string[] Remember(string value)
    {
        memory.Add(value);
        return [.. memory];
    }

    [HttpPost("/raw-cache/{value}")]
    public Task UseSharedCacheKey(string value) =>
        services.GetRequiredService<ICacheDriver>().ExecuteAsync(new CacheOperation("mine", "latest", CacheVerb.Put, value, TimeSpan.FromMinutes(1)));

    [HttpPost("/raw-disk/{value}")]
    public async Task UseSharedPath(string value, CancellationToken cancellationToken)
    {
        using var content = Text(value);
        await services.GetRequiredService<IFilesystemDriver>().PutAsync("latest.txt", content, Visibility.Private, cancellationToken).ConfigureAwait(false);
    }

    [HttpPost("/central-messages/{value}")]
    public Task SendFromCentralWork(string value, CancellationToken cancellationToken) =>
        tenancy.RunCentralAsync(central => SendAsync(central, value, cancellationToken));

    /// <summary>Always uses the database of tenant aa.</summary>
    [HttpPost("/fixed-tenant/{value}")]
    public async Task UseOneTenant(string value, CancellationToken cancellationToken)
    {
        var tenant = await services.GetRequiredService<ITenantStore>().FindByCodeAsync("aa", cancellationToken).ConfigureAwait(false);
        await tenancy.RunAsync(tenant!, scoped => InsertAsync(scoped, value, cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>Copies the items of every tenant into the current one.</summary>
    [HttpPost("/copy/{value}")]
    public async Task CopyEveryTenant(string value, CancellationToken cancellationToken)
    {
        await InsertAsync(services, value, cancellationToken).ConfigureAwait(false);
        var found = new List<string>();
        foreach (var tenant in await services.GetRequiredService<ITenantStore>().ListAsync(cancellationToken).ConfigureAwait(false))
            found.AddRange(await tenancy.RunAsync(tenant, scoped => scoped.GetRequiredService<IDatabaseConnection>().QueryAsync(
                SqlQuery.Raw("select name from items"), static row => row.GetString(0), cancellationToken)).ConfigureAwait(false));
        await InsertAsync(services, string.Join(',', found), cancellationToken).ConfigureAwait(false);
    }

    [HttpPost("/refused")]
    public IActionResult Refuse() => NotFound();

    [HttpPost("/moved")]
    public IActionResult Move() => Redirect("/elsewhere");

    [HttpPost("/correct-and-moved/{value}")]
    public async Task<IActionResult> StoreAndMove(string value, CancellationToken cancellationToken)
    {
        await StoreCorrectly(value, cancellationToken).ConfigureAwait(false);
        return Move();
    }

    private static MemoryStream Text(string value) => new(Encoding.UTF8.GetBytes(value));

    private static Task<int> InsertAsync(IServiceProvider scoped, string value, CancellationToken cancellationToken) =>
        scoped.GetRequiredService<IDatabaseConnection>().ExecuteAsync(
            $"insert into items (id, name) values ({Guid.NewGuid().ToString()}, {value})", cancellationToken);

    private static async Task SendAsync(IServiceProvider scoped, string value, CancellationToken cancellationToken)
    {
        await scoped.GetRequiredService<QueueManager>().DispatchAsync(new AddItemJob { Name = value }, cancellationToken).ConfigureAwait(false);
        await scoped.GetRequiredService<IBroadcaster>().BroadcastAsync(
            ["orders.1"], "saved", new Dictionary<string, object?> { ["value"] = value }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
