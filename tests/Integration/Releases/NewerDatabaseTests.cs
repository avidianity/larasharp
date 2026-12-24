using Larasharp.Tests.Integration.Tenancy;
using Larasharp.Tests.Support.Tenancy;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>
/// Starts an old release on databases that already have the migrations of a newer release.
/// This happens between the migrations and the switch of a deploy, and after a failed deploy.
/// </summary>
[Trait("Category", "Integration")]
public sealed class NewerDatabaseTests
{
    private static CancellationToken Token => TenancyWorkspace.Token;

    [UnixDatabaseFact]
    public Task AnOldReleaseStartsOnNewerDatabases() => TenancyDrivers.RunAsync("pgsql", async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(false);
        await MigrateAsNewerReleaseAsync(app).ConfigureAwait(false);
        var (refused, output) = await app.TryRunAsync("migrate:status").ConfigureAwait(false);
        Assert.True(refused != 0, output);
        var port = FreePort();

        var web = ReleaseProcess.Start(app, "old", "serve", $"--urls=http://127.0.0.1:{port}");
        await using var webLifetime = web.ConfigureAwait(false);
        var worker = ReleaseProcess.Start(app, "old", "queue:work");
        await using var workerLifetime = worker.ConfigureAwait(false);
        var scheduler = ReleaseProcess.Start(app, "old", "schedule:work");
        await using var schedulerLifetime = scheduler.ConfigureAwait(false);
        await app.UseAsync(services => services.GetRequiredService<Framework.Queue.QueueManager>()
            .DispatchAsync(new HoldJob { Name = "only" }, Token)).ConfigureAwait(false);

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        await web.WaitUntilAsync(async () => await StatusAsync(http, "/ready", "127.0.0.1").ConfigureAwait(false) == HttpStatusCode.OK).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(http, "/items", "aa.example.com").ConfigureAwait(false));
        await worker.WaitForAsync("old: end only").ConfigureAwait(false);
        await scheduler.WaitForAsync("old: after").ConfigureAwait(false);

        foreach (var process in (ReleaseProcess[])[web, worker, scheduler])
        {
            process.Terminate();
            await process.ExitsAsync().ConfigureAwait(false);
        }
    }, "QUEUE_CONNECTION=database\nAPP_INSTANCE=cell-a\n", new JobTypes());

    /// <summary>Applies one more migration to each database, and then takes the files away, because the old release does not have them.</summary>
    private static async Task MigrateAsNewerReleaseAsync(TenancyWorkspace app)
    {
        const string Name = "20991231000000_newer.sql";
        string[] files = [app.PathOf("database", "migrations", "pgsql", Name), app.PathOf("database", "tenant", "migrations", "pgsql", Name)];
        foreach (var file in files)
            await File.WriteAllTextAsync(file, "create table newer (id bigint primary key);", Token).ConfigureAwait(false);
        await app.RunAsync("migrate").ConfigureAwait(false);
        await app.RunAsync("tenant:migrate").ConfigureAwait(false);
        foreach (var file in files)
            File.Delete(file);
    }

    private static async Task<HttpStatusCode?> StatusAsync(HttpClient http, string path, string host)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Host = host;
        try
        {
            using var response = await http.SendAsync(request, Token).ConfigureAwait(false);
            return response.StatusCode;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
