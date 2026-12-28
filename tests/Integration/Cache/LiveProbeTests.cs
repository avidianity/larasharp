using Larasharp.Tests.Integration.Releases;
using Larasharp.Tests.Integration.Tenancy;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Integration.Cache;

[Trait("Category", "Integration")]
public sealed class LiveProbeTests
{
    [UnixDatabaseFact]
    public Task RefusedLoginAfterStartupIsReportedOnce() => TenancyDrivers.RunAsync("pgsql", async app =>
    {
        var role = "probe_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        Task Execute(string sql) => TemplateDatabase.ExecuteAsync(app.Postgres!, sql);
        await Execute($"create role {role} login password '{password}'").ConfigureAwait(false);
        try
        {
            await Execute($"grant usage on schema framework to {role}; grant select on all tables in schema framework to {role}").ConfigureAwait(false);
            var path = app.PathOf(".env");
            var config = new NpgsqlConnectionStringBuilder(app.Postgres);
            var settings = (await File.ReadAllTextAsync(path, TenancyWorkspace.Token).ConfigureAwait(false)).Replace("LOG_CHANNEL=null", "LOG_CHANNEL=single", StringComparison.Ordinal)
                .Replace($"DB_USERNAME={config.Username}", $"DB_USERNAME={role}", StringComparison.Ordinal)
                .Replace($"DB_PASSWORD={config.Password}", $"DB_PASSWORD={password}", StringComparison.Ordinal);
            await File.WriteAllTextAsync(path, settings, TenancyWorkspace.Token).ConfigureAwait(false);
            var server = ReleaseProcess.Start(app, "test", "serve", "--urls=http://127.0.0.1:0");
            await using var lifetime = server.ConfigureAwait(false);
            const string Listening = "Now listening on: ";
            await server.WaitUntilAsync(() => Task.FromResult(server.Output.Contains(Listening, StringComparison.Ordinal))).ConfigureAwait(false);
            var address = server.Output.Split(Listening, StringSplitOptions.None)[1].Split('\n')[0].Trim();
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            await Execute($"alter role {role} password '{Guid.NewGuid():N}'; select pg_terminate_backend(pid) from pg_stat_activity where usename='{role}'").ConfigureAwait(false);
            for (var i = 0; i < 3; i++)
            {
                using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), TenancyWorkspace.Token).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(TenancyWorkspace.Token).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.DoesNotContain("28P01", body, StringComparison.Ordinal);
                Assert.DoesNotContain(role, body, StringComparison.Ordinal);
            }
            server.Terminate();
            await server.ExitsAsync().ConfigureAwait(false);
            Assert.DoesNotContain("28P01", server.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("dbug:", server.Output, StringComparison.Ordinal);
            var log = await File.ReadAllLinesAsync(app.PathOf("storage/logs/larasharp.log"), TenancyWorkspace.Token).ConfigureAwait(false);
            Assert.Single(log, line => line.Contains("28P01", StringComparison.Ordinal));
        }
        finally
        {
            await Execute($"drop owned by {role}; drop role {role}").ConfigureAwait(false);
        }
    }, "LOG_LEVEL=warning\nQUEUE_CONNECTION=database\n");
}
