using Larasharp.Framework.Authorization;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Routing;
using Microsoft.AspNetCore.Mvc;
using System.Text;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Uses every kind of storage that must be separate per tenant.</summary>
internal sealed class TenantItemsController(ITenancy tenancy, IServiceProvider services) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/tenant")]
    public string Tenant() => $"{tenancy.Required.Code}:{services.GetRequiredService<IContextRepository>().Get("tenant")}";

    [HttpPost("/webhooks/{key}")]
    public string Webhook(string key) => $"{tenancy.Required.Code}:{key.Length}";

    [HttpGet("/central")]
    [CentralRoute]
    public string Central() => tenancy.Current?.Code ?? "none";

    [HttpGet("/central/database")]
    [CentralRoute]
    public string CentralDatabase() => services.GetRequiredService<IDatabaseConnection>().Name;

    [HttpGet("/health")]
    [HealthRoute]
    public string Health() => tenancy.Current?.Code ?? "ok";

    [HttpGet("/health/ready")]
    [HealthRoute]
    public async Task<string> Ready(CancellationToken cancellationToken)
    {
        await services.GetRequiredService<ICentralDatabase>().Connection.ScalarAsync<int>($"select 1", cancellationToken).ConfigureAwait(false);
        return tenancy.Current?.Code ?? "ready";
    }

    [HttpGet("/failure")]
    public string Failure() => throw new TimeoutException("failure of " + tenancy.Required.Code);

    [HttpGet("/failure/{message}")]
    public string SameFailure(string message) => throw new TimeoutException(tenancy.Current is null ? "none" : message);

    /// <summary>Reads the tenant and its rows in the callbacks that run when the response starts and after it ends.</summary>
    [HttpGet("/callbacks")]
    public string Callbacks()
    {
        var context = HttpContext;
        var completed = services.GetRequiredService<TaskCompletionSource<string>>();
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["X-Starting"] = tenancy.Current?.Code ?? "none";
            return Task.CompletedTask;
        });
        context.Response.OnCompleted(async () =>
        {
            try
            {
                var names = await ReadNamesAsync(context.RequestServices, CancellationToken.None).ConfigureAwait(false);
                completed.SetResult($"{tenancy.Current?.Code}:{string.Concat(names)}");
            }
            catch (InvalidOperationException error)
            {
                completed.SetException(error);
            }
        });
        return tenancy.Required.Code;
    }

    /// <summary>Names the user that callbacks see after the response, when this tenant, another tenant and central work registered them.</summary>
    [HttpGet("/callbacks/actors/{other}")]
    public async Task CallbackActors(string other, CancellationToken cancellationToken)
    {
        var context = HttpContext;
        var completed = services.GetRequiredService<TaskCompletionSource<string>>();
        var actors = new List<string>();
        var tenant = await services.GetRequiredService<ITenantStore>().FindByCodeAsync(other, cancellationToken).ConfigureAwait(false);

        // The server runs the callback that was registered first at the end.
        context.Response.OnCompleted(() =>
        {
            AddActor();
            completed.SetResult(string.Join(',', actors));
            return Task.CompletedTask;
        });
        await tenancy.RunAsync(tenant!, _ => Register()).ConfigureAwait(false);
        await tenancy.RunCentralAsync(_ => Register()).ConfigureAwait(false);

        Task Register()
        {
            context.Response.OnCompleted(() =>
            {
                AddActor();
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        }

        void AddActor() => actors.Add($"{tenancy.Current?.Code ?? "central"}:{ActorOf(context.RequestServices)}");
    }

    /// <summary>Names the user that work sees in this tenant, in another tenant, and without a tenant.</summary>
    [HttpGet("/actor/{other}")]
    public async Task<string> Actor(string other, CancellationToken cancellationToken)
    {
        var tenant = await services.GetRequiredService<ITenantStore>().FindByCodeAsync(other, cancellationToken).ConfigureAwait(false);
        return string.Join(',',
            ActorOf(services),
            await tenancy.RunAsync(tenancy.Required, static same => Task.FromResult(ActorOf(same))).ConfigureAwait(false),
            await tenancy.RunAsync(tenant!, static nested => Task.FromResult(ActorOf(nested))).ConfigureAwait(false),
            await tenancy.RunCentralAsync(static central => Task.FromResult(ActorOf(central))).ConfigureAwait(false),
            ActorOf(services));
    }

    [HttpGet("/items")]
    public Task<IReadOnlyList<string>> Items(CancellationToken cancellationToken) => ReadNamesAsync(services, cancellationToken);

    [HttpPost("/items/{id}/{name}")]
    [Idempotent]
    public async Task<string> Add(string id, string name, CancellationToken cancellationToken)
    {
        await services.GetRequiredService<IDatabaseConnection>()
            .ExecuteAsync($"insert into items (id, name) values ({id}, {name})", cancellationToken).ConfigureAwait(false);
        return tenancy.Required.Code;
    }

    [HttpPost("/jobs/{name}")]
    public Task QueueItem(string name, CancellationToken cancellationToken) =>
        services.GetRequiredService<QueueManager>().DispatchAsync(new AddItemJob { Name = name }, cancellationToken);

    [HttpGet("/cookie")]
    public string QueueCookie()
    {
        Cookies.Queue("tenant", tenancy.Required.Code);
        return tenancy.Required.Code;
    }

    /// <summary>Sets a cookie of this response in work without a tenant.</summary>
    [HttpGet("/cookie/central")]
    public Task SetCookieInCentralWork() => tenancy.RunCentralAsync(_ =>
    {
        Response.Cookies.Append("tenant", "from central work");
        return Task.CompletedTask;
    });

    [HttpGet("/cookie/value")]
    public string ReadCookie() => Request.Cookies["tenant"] ?? "none";

    [HttpGet("/limited")]
    [Throttle("sign-in")]
    public string Limited() => tenancy.Required.Code;

    [HttpPut("/cache/{key}/{value}")]
    public async Task<bool> PutCache(string key, string value) =>
        await services.GetRequiredService<CacheStore>().AddAsync(key, value, TimeSpan.FromMinutes(1)).ConfigureAwait(false);

    [HttpGet("/cache/{key}")]
    public async Task<string> GetCache(string key) =>
        await services.GetRequiredService<CacheStore>().GetAsync(key).ConfigureAwait(false) ?? "none";

    [HttpPut("/disk/{path}")]
    public async Task<Uri> PutFile(string path, CancellationToken cancellationToken)
    {
        var disk = services.GetRequiredService<FilesystemManager>().Disk();
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("file of " + tenancy.Required.Code));
        await disk.PutAsync(path, content, cancellationToken: cancellationToken).ConfigureAwait(false);
        return disk.TemporaryUrl(path, TimeSpan.FromMinutes(5));
    }

    [HttpPut("/public/{path}")]
    public async Task<Uri> PutPublicFile(string path, CancellationToken cancellationToken)
    {
        var disk = services.GetRequiredService<FilesystemManager>().Disk();
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("file of " + tenancy.Required.Code));
        await disk.PutAsync(path, content, Visibility.Public, cancellationToken).ConfigureAwait(false);
        return disk.Url(path);
    }

    /// <summary>Names the host of a file URL in this tenant, in another tenant, and without a tenant.</summary>
    [HttpGet("/file-hosts/{other}")]
    public async Task<string> FileHosts(string other, CancellationToken cancellationToken)
    {
        var tenant = await services.GetRequiredService<ITenantStore>().FindByCodeAsync(other, cancellationToken).ConfigureAwait(false);
        return string.Join(',',
            await tenancy.RunAsync(tenancy.Required, static same => Task.FromResult(FileHost(same))).ConfigureAwait(false),
            await tenancy.RunAsync(tenant!, static nested => Task.FromResult(FileHost(nested))).ConfigureAwait(false),
            await tenancy.RunCentralAsync(static central => Task.FromResult(FileHost(central))).ConfigureAwait(false));
    }

    [HttpGet("/files/{**path}")]
    public Task Download() => SignedDownload.DownloadAsync(
        HttpContext, services.GetRequiredService<FilesystemManager>().Disk(), services.GetRequiredService<ApplicationOptions>());

    /// <summary>Reads the tenant many times across awaits, parallel tasks, and work that outlives none of them.</summary>
    [HttpGet("/busy")]
    public async Task<string> Busy(CancellationToken cancellationToken)
    {
        var code = tenancy.Required.Code;
        await Task.Yield();
        var parallel = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(
            () => tenancy.RunAsync(tenancy.Required, async scoped =>
            {
                await Task.Delay(1, cancellationToken).ConfigureAwait(false);
                return string.Concat(await ReadNamesAsync(scoped, cancellationToken).ConfigureAwait(false));
            }), cancellationToken))).ConfigureAwait(false);
        var names = await ReadNamesAsync(services, cancellationToken).ConfigureAwait(false);
        return string.Join(',', parallel.Append(code).Append(tenancy.Required.Code).Concat(names).Distinct());
    }

    private static string FileHost(IServiceProvider services) =>
        services.GetRequiredService<FilesystemManager>().Disk().TemporaryUrl("same.txt", TimeSpan.FromMinutes(5)).Host;

    private static string ActorOf(IServiceProvider services) => services.GetRequiredService<AccessActor>() is Actor user ? user.Name : "none";

    private static Task<IReadOnlyList<string>> ReadNamesAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<IDatabaseConnection>().QueryAsync(
            SqlQuery.Raw("select name from items order by id"), static row => row.GetString(0), cancellationToken);
}
