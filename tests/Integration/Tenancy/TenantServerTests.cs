using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Verifies tenant databases on a second PostgreSQL server, read replicas, connection strings and concurrent creation.</summary>
[Trait("Category", "Integration")]
public sealed class TenantServerTests(SecondServer second)
{
    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, InlineData("pgsql")]
    public Task TenantWithOwnServerAndLoginLivesOnlyOnThatServer(string driver) => RunRemoteAsync(driver, "", async (app, remote, user) =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(true);
        await WriteItemAsync(app, "remote").ConfigureAwait(true);
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
        {
            var db = scoped.GetRequiredService<IDatabaseConnection>();
            Assert.Equal("remote", await db.ScalarAsync<string>($"select name from items where id = '1'", Token).ConfigureAwait(true));
            Assert.Equal(user, await db.ScalarAsync<string>($"select current_user::text", Token).ConfigureAwait(true));
        })).ConfigureAwait(true);

        var database = app.DatabaseName("aa");
        Assert.True(await DatabaseExistsAsync(remote.ConnectionString, database).ConfigureAwait(true));
        Assert.False(await DatabaseExistsAsync(app.Postgres!, database).ConfigureAwait(true));
    });

    [DatabaseTheory, InlineData("pgsql")]
    public async Task CentralReadHostsServeOnlyTenantsOnCentralServer(string driver)
    {
        var central = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TEST_DATABASE_URL"));
        // Other tests reach the central server as localhost, so the forwarder must not share its port.
        var replica = new TcpForwarder(IPAddress.Loopback, 0, IPAddress.Parse(central.Host!), central.Port);
        await using var replicaLifetime = replica.ConfigureAwait(true);
        var environment = $"DB_READ_HOSTS=127.0.0.1:{replica.Port}\nDB_STICKY=false\n";

        await TenancyDrivers.RunAsync(
            driver,
            async app =>
            {
                await app.CreateTenantsAsync("aa").ConfigureAwait(true);
                await WriteItemAsync(app, "central").ConfigureAwait(true);
                replica.Reset();
                Assert.Equal("central", await ReadItemAsync(app).ConfigureAwait(true));
                Assert.True(replica.Connections > 0);
            },
            environment).ConfigureAwait(true);

        await RunRemoteAsync(driver, environment, async (app, _, _) =>
        {
            await app.CreateTenantsAsync("aa").ConfigureAwait(true);
            await WriteItemAsync(app, "other").ConfigureAwait(true);
            replica.Reset();
            Assert.Equal("other", await ReadItemAsync(app).ConfigureAwait(true));
            Assert.Equal(0, replica.Connections);
        }).ConfigureAwait(true);
    }

    [DatabaseTheory, InlineData("pgsql")]
    public Task CentralConnectionStringWithReadStringNeverSendsRemoteTenantReadsToReplica(string driver) => RunRemoteAsync(driver, "", async (app, remote, _) =>
    {
        var central = new NpgsqlConnectionStringBuilder(app.Postgres!);
        var replica = new TcpForwarder(IPAddress.Loopback, 0, IPAddress.Parse(central.Host!), central.Port);
        await using var replicaLifetime = replica.ConfigureAwait(true);
        var readString = new NpgsqlConnectionStringBuilder(app.Postgres!) { Host = "127.0.0.1", Port = replica.Port }.ConnectionString;
        var overrideManager = new ConnectionStringModule(app.Postgres!, readString);

        await app.CreateTenantsAsync("aa").ConfigureAwait(true);
        await WriteItemAsync(app, "remote", overrideManager).ConfigureAwait(true);
        replica.Reset();
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
        {
            var db = scoped.GetRequiredService<IDatabaseConnection>();
            Assert.Same(db.WriteSource, db.ReadSource);
            Assert.Equal("remote", await db.ScalarAsync<string>($"select name from items where id = '1'", Token).ConfigureAwait(true));
        }), overrideManager).ConfigureAwait(true);

        var database = app.DatabaseName("aa");
        Assert.Equal(0, replica.Connections);
        Assert.False(await DatabaseExistsAsync(app.Postgres!, database).ConfigureAwait(true));
        Assert.True(await DatabaseExistsAsync(remote.ConnectionString, database).ConfigureAwait(true));
    });

    [DatabaseTheory, InlineData("pgsql")]
    public Task ConcurrentDatabaseCreationSucceedsForBothCallers(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        var tenant = new Tenant(Guid.NewGuid(), "race", "race", "UTC", TenantStatus.Provisioning, app.DatabaseName("race"));
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        Task CreateOnceAsync() => Task.Run(() => app.UseAsync(async services =>
        {
            var connections = services.GetRequiredService<TenantConnections>();
            if (Interlocked.Increment(ref arrived) == 2)
                go.TrySetResult();
            await go.Task.WaitAsync(Token).ConfigureAwait(false);
            await connections.CreateIfMissingAsync(tenant, Token).ConfigureAwait(false);
        }), Token);

        await Task.WhenAll(CreateOnceAsync(), CreateOnceAsync()).ConfigureAwait(true);
        Assert.True(await DatabaseExistsAsync(app.Postgres!, tenant.DatabaseName).ConfigureAwait(true));
    });

    private async Task RunRemoteAsync(
        string driver, string extraEnvironment, Func<TenancyWorkspace, NpgsqlConnectionStringBuilder, string, Task> test)
    {
        var remote = new NpgsqlConnectionStringBuilder(await second.GetAddressAsync().ConfigureAwait(false));
        var user = "u" + Guid.NewGuid().ToString("N");
        await TemplateDatabase.ExecuteAsync(remote.ConnectionString, $"create role {user} login createdb password '{user}'").ConfigureAwait(false);
        string? database = null;
        try
        {
            var env = $"{extraEnvironment}TENANCY_DB_HOST={remote.Host}\nTENANCY_DB_PORT={remote.Port}\nTENANCY_DB_USERNAME={user}\nTENANCY_DB_PASSWORD={user}";
            await TenancyDrivers.RunAsync(driver, async app =>
            {
                database = app.DatabaseName("aa");
                await test(app, remote, user).ConfigureAwait(false);
            }, env).ConfigureAwait(false);
        }
        finally
        {
            if (database is not null)
                await TemplateDatabase.ExecuteAsync(remote.ConnectionString, $"drop database if exists \"{database}\" with (force)").ConfigureAwait(false);
            await TemplateDatabase.ExecuteAsync(remote.ConnectionString, $"drop role if exists {user}").ConfigureAwait(false);
        }
    }

    private static Task WriteItemAsync(TenancyWorkspace app, string name, params IServiceProviderModule[] modules) =>
        app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", scoped =>
            scoped.GetRequiredService<IDatabaseConnection>().OnWrite().ExecuteAsync($"insert into items (id, name) values ('1', {name})", Token)), modules);

    private static async Task<string?> ReadItemAsync(TenancyWorkspace app, params IServiceProviderModule[] modules)
    {
        string? value = null;
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
            value = await scoped.GetRequiredService<IDatabaseConnection>().ScalarAsync<string>($"select name from items where id = '1'", Token).ConfigureAwait(false)), modules).ConfigureAwait(false);
        return value;
    }

    private static async Task<bool> DatabaseExistsAsync(string connectionString, string database)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using var lifetime = connection.ConfigureAwait(false);
        await connection.OpenAsync(Token).ConfigureAwait(false);
        using var command = new NpgsqlCommand("select exists(select 1 from pg_database where datname = $1)", connection) { Parameters = { new() { Value = database } } };
        return (bool)(await command.ExecuteScalarAsync(Token).ConfigureAwait(false))!;
    }

    private sealed class ConnectionStringModule(string writeConnectionString, string readConnectionString) : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            var options = PostgresConnectionOptions.FromConnectionString("default", writeConnectionString, readConnectionString, sticky: false);
            services.Replace(ServiceDescriptor.Singleton<IDatabaseManager>(_ =>
                new DatabaseManager(new Dictionary<string, IDatabaseDriver> { ["pgsql"] = new PostgresDatabaseDriver() }, options)));
        }
    }

    private sealed class TcpForwarder : IAsyncDisposable
    {
        private readonly TcpListener listener;
        private readonly IPAddress targetHost;
        private readonly int targetPort;
        private readonly CancellationTokenSource stop = new();
        private readonly Task acceptLoop;
        private int connections;

        internal TcpForwarder(IPAddress listenHost, int listenPort, IPAddress targetHost, int targetPort)
        {
            this.targetHost = targetHost;
            this.targetPort = targetPort;
            listener = new TcpListener(listenHost, listenPort);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptLoop = AcceptAsync();
        }

        internal int Port { get; }
        internal int Connections => Volatile.Read(ref connections);
        internal void Reset() => Interlocked.Exchange(ref connections, 0);

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync().ConfigureAwait(false);
            listener.Dispose();
            await acceptLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }

                Interlocked.Increment(ref connections);
                _ = ForwardAsync(client);
            }
        }

        private async Task ForwardAsync(TcpClient incoming)
        {
            using (incoming)
            using (var outgoing = new TcpClient())
            {
                try
                {
                    await outgoing.ConnectAsync(targetHost, targetPort, stop.Token).ConfigureAwait(false);
                    var a = incoming.GetStream();
                    var b = outgoing.GetStream();
                    await Task.WhenAny(a.CopyToAsync(b, stop.Token), b.CopyToAsync(a, stop.Token)).ConfigureAwait(false);
                }
                catch (Exception error) when (error is OperationCanceledException or IOException or SocketException)
                {
                }
            }
        }
    }
}
