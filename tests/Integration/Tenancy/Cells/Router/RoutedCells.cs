using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using System.Globalization;
using System.Text.Json;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Router;

/// <summary>Two running cells and a router in front of them, on one central database.</summary>
internal sealed class RoutedCells(CellApp app, TenancyWebApp first, TenancyWebApp second, RouterApp router)
{
    internal const string Shared = "api.example.com";
    internal const string Header = "X-Customer";
    private const string FileAddress = "https://files.example.com/files/";

    internal TenancyWebApp First => first;

    internal TenancyWebApp Second => second;

    internal RouterApp Router => router;

    /// <summary>Runs a test where <c>cell-a</c> serves <c>aa</c>, <c>cell-b</c> serves <c>bb</c>, and both serve a shared host.</summary>
    internal static Task RunAsync(Func<CellApp, RoutedCells, Task> test, Func<CellApp, string, Task<TenancyWebApp>>? start = null) => CellApp.RunInCellAsync(async app =>
    {
        app.UseRedisCache();
        app.Set("TENANCY_SHARED_HOSTS", Shared);
        app.Set("TENANCY_HEADER", Header);
        app.Set("OAUTH_PRIVATE_KEY", SigningKeys.Generate());
        app.Set("OAUTH_CONSENT_URL", "https://admin.example.com/consent");
        start ??= static (app, _) => TenancyWebApp.StartAsync(app.Workspace, controllers: [typeof(TenantCredentialsController)], modules: new OAuthServiceProvider());
        var first = await StartAsync(app, "cell-a", start).ConfigureAwait(false);
        await using var firstLifetime = first.ConfigureAwait(false);
        var second = await StartAsync(app, "cell-b", start).ConfigureAwait(false);
        await using var secondLifetime = second.ConfigureAwait(false);
        var router = await StartRouterAsync(app, null, ("TENANCY_SHARED_HOSTS", Shared), ("TENANCY_HEADER", Header), ("FILESYSTEM_URL", FileAddress)).ConfigureAwait(false);
        await using var routerLifetime = router.ConfigureAwait(false);
        await WaitUntilReadyAsync(router).ConfigureAwait(false);
        await test(app, new RoutedCells(app, first, second, router)).ConfigureAwait(false);
    });

    /// <summary>Starts a router on the central database of the test. A later setting wins.</summary>
    internal static Task<RouterApp> StartRouterAsync(CellApp app, TimeProvider? time, params (string Name, string Value)[] settings) =>
        RouterApp.StartAsync(time, SettingsOf(app, settings));

    /// <summary>Lists the settings of a router on the central database of the test.</summary>
    internal static (string Name, string Value)[] SettingsOf(CellApp app, params (string Name, string Value)[] settings)
    {
        var central = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres);
        return
        [
            ("DB_HOST", central.Host!),
            ("DB_PORT", central.Port.ToString(CultureInfo.InvariantCulture)),
            ("DB_DATABASE", central.Database!),
            ("DB_USERNAME", central.Username!),
            ("DB_PASSWORD", central.Password!),
            ("TENANCY_CENTRAL_HOSTS", "admin.example.com"),
            .. settings,
        ];
    }

    internal static Task WaitUntilReadyAsync(RouterApp router) => CellApp.WaitAsync(() => Task.FromResult(router.Table.IsReady));

    /// <summary>Lets the cells and the router read a change now, instead of with their next heartbeats.</summary>
    internal async Task BeatAsync()
    {
        await CellApp.BeatAsync(first.Web.Services).ConfigureAwait(false);
        await CellApp.BeatAsync(second.Web.Services).ConfigureAwait(false);
        // The loop of the router uses the same connection, so the test waits for it.
        var revision = Guid.Parse((await app.ExecuteAsync("select revision from framework.cell_routing").ConfigureAwait(false)).Single());
        await CellApp.WaitAsync(() => Task.FromResult(router.Table.Last!.Revision == revision)).ConfigureAwait(false);
    }

    /// <summary>Lets the cell of a tenant create everything that can name this tenant on the shared host.</summary>
    internal async Task<RoutedRequest[]> CreateRequestsAsync(TenancyWebApp cell, string code)
    {
        var host = code + ".example.com";
        var (jwt, oauth) = await IssuedTokens.CreateAsync(cell, code).ConfigureAwait(false);
        var key = await TenantKeyOutput.CreateAsync(app.Workspace, code, "webhook").ConfigureAwait(false);
        var name = $"{code}:{code}";
        return
        [
            new("GET", host, "/tenant", name),
            new("GET", Shared, "/tenant", name, ("Authorization", "Bearer " + jwt)),
            new("GET", Shared, "/tenant", name, ("Authorization", "Bearer " + oauth)),
            new("GET", Shared, "/tenant", name, ("Origin", "https://" + host)),
            new("GET", Shared, "/tenant", name, (Header, code)),
            new("GET", Shared, await PutAsync("/disk/signed.txt").ConfigureAwait(false), "file of " + code),
            new("GET", Shared, await PutAsync("/public/open.txt").ConfigureAwait(false), "file of " + code),
            new("POST", Shared, "/webhooks/" + key, $"{code}:{key.Length}"),
        ];

        async Task<string> PutAsync(string path)
        {
            using var response = await router.SendAsync("PUT", host, path).ConfigureAwait(false);
            return JsonSerializer.Deserialize<Uri>(await response.Content.ReadAsStringAsync(CellApp.Token).ConfigureAwait(false))!.PathAndQuery;
        }
    }

    /// <summary>Sends a request through the router, and returns the body or the status of a refusal.</summary>
    internal async Task<string> SendAsync(RoutedRequest request)
    {
        using var response = await router.SendAsync(request.Method, request.Host, request.Path, body: null, request.Headers).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return (await response.Content.ReadAsStringAsync(CellApp.Token).ConfigureAwait(false)).Trim('"');
        return $"{(int)response.StatusCode}{(response.Headers.RetryAfter is null ? string.Empty : " with Retry-After")}";
    }

    private static async Task<TenancyWebApp> StartAsync(CellApp app, string name, Func<CellApp, string, Task<TenancyWebApp>> start)
    {
        app.Set("APP_INSTANCE", name);
        var cell = await start(app, name).ConfigureAwait(false);
        await app.ExecuteAsync($"update framework.cells set api_url = '{cell.Web.Urls.Single()}' where name = '{name}'").ConfigureAwait(false);
        return cell;
    }
}
