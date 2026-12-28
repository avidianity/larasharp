using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Snapshots;
using Npgsql;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

/// <summary>
/// Compares the lock store of an application with <c>Snapshots/lock-stores.txt</c> for every combination of the settings that take part in the choice.
/// No server listens, so the error of the first call shows which store the application really uses.
/// </summary>
public sealed class LockStoreChoiceTests : IDisposable
{
    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("locks ");

    public void Dispose() => workspace.Delete(true);

    [Fact]
    public async Task EveryCombinationOfSettingsKeepsItsLockStore()
    {
        var lines = new List<string>();
        foreach (var queue in (string[])["sync", "null", "database", "redis"])
        {
            foreach (var database in (string[])["none", "pgsql", "sqlite"])
            {
                foreach (var redis in (string[])["none", "configured"])
                {
                    foreach (var cache in (string[])["array", "database", "redis"])
                        lines.Add($"queue {queue}, database {database}, redis {redis}, cache {cache}: {await FindAsync(queue, database, redis, cache).ConfigureAwait(true)}");
                }
            }
        }

        SnapshotFile.AssertEqual("tests/Unit/Queue/Snapshots/lock-stores.txt", lines);
    }

    private async Task<string> FindAsync(string queue, string database, string redis, string cache)
    {
        File.Delete(Path.Combine(workspace.FullName, ".env"));
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["QUEUE_CONNECTION"] = queue,
            ["CACHE_STORE"] = cache,
            ["DB_CONNECTION"] = database == "sqlite" ? "sqlite" : "pgsql",
            ["DB_DATABASE"] = database == "sqlite" ? Path.Combine(workspace.FullName, "locks.sqlite") : "locks",
            ["DB_HOST"] = "127.0.0.1",
            ["DB_PORT"] = "1",
            ["DB_PASSWORD"] = database == "pgsql" ? "secret" : "",
            ["REDIS_CONNECTION"] = redis == "none" ? "" : "127.0.0.1:1,connectTimeout=100,connectRetry=1",
        });
        WebApplication app;
        try
        {
            app = ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(Packages.All).CreateWeb([], root: workspace.FullName);
        }
        catch (InvalidDataException)
        {
            return "refused";
        }

        await using (app.ConfigureAwait(true))
        {
            try
            {
                ConfigurationServiceProvider.CheckSettings(app.Services, TestContext.Current.CancellationToken);
            }
            catch (InvalidDataException)
            {
                return "refused";
            }
            return await NameAsync(app.Services.GetRequiredService<IAtomicStore>()).ConfigureAwait(true);
        }
    }

    private static async Task<string> NameAsync(IAtomicStore store)
    {
        try
        {
            Assert.Null(await store.GetAsync("key", TestContext.Current.CancellationToken).ConfigureAwait(true));
            return "memory";
        }
        catch (FileNotFoundException) when (store is Larasharp.Framework.Queue.Locks.DatabaseAtomicStore)
        {
            return "job_atomics";
        }
        catch (NpgsqlException)
        {
            return "job_atomics";
        }
        catch (RedisConnectionException)
        {
            return "Redis";
        }
    }
}
