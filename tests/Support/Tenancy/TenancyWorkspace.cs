using Larasharp.Framework.Configuration;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Npgsql;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>A project folder of an application with the tenancy package, on SQLite or on a PostgreSQL server.</summary>
internal sealed class TenancyWorkspace : IAsyncDisposable
{
    private readonly TempWorkspace workspace = new("tenancy-");
    private readonly string? postgres;
    private readonly string prefix = $"t{Guid.NewGuid():N}"[..12] + "_";

    private TenancyWorkspace(string? postgres, string? environment)
    {
        this.postgres = postgres;
        workspace.WriteOwnerOnly(".env", Environment() + environment + "\n");
    }

    internal static CancellationToken Token => TestContext.Current.CancellationToken;

    internal string Root => workspace.Root;

    /// <summary>Gets the connection string of the central database on PostgreSQL.</summary>
    internal string? Postgres => postgres;

    internal string Driver => postgres is null ? "sqlite" : "pgsql";

    internal Action<SettingsStore>? Configure { get; set; }

    internal IServiceProviderModule[] Modules { get; init; } = [];

    /// <summary>Installs the package, and migrates the central database.</summary>
    internal static async Task<TenancyWorkspace> CreateAsync(string? postgres = null, string? environment = null, params IServiceProviderModule[] modules)
    {
        var created = new TenancyWorkspace(postgres, environment) { Modules = modules };
        created.AddStarterMigrations();
        await created.RunAsync("tenant:install").ConfigureAwait(false);
        await created.RunAsync("migrate").ConfigureAwait(false);
        created.AddMigration("20260201000000_items", "create table items (id text primary key, name text not null);", "drop table items;");
        return created;
    }

    /// <summary>Continues from a copy of a database that <see cref="CreateAsync"/> prepared, and from the files that <see cref="ReadDatabaseFolder"/> read.</summary>
    internal static TenancyWorkspace Open(string postgres, DatabaseTemplate template, string? environment, IServiceProviderModule[] modules)
    {
        var opened = new TenancyWorkspace(postgres, environment) { Modules = modules };
        foreach (var (path, text) in template.Files)
        {
            if (text is null)
                opened.workspace.CreateSubdirectory(path);
            else
                opened.workspace.WriteFile(path, text);
        }

        return opened;
    }

    /// <summary>Reads what the commands so far left in the folder of the SQL files. A folder has no text.</summary>
    internal IReadOnlyDictionary<string, string?> ReadDatabaseFolder() =>
        new DirectoryInfo(PathOf("database")).EnumerateFileSystemInfos("*", SearchOption.AllDirectories).ToDictionary(
            entry => Path.GetRelativePath(Root, entry.FullName),
            static entry => entry is FileInfo ? File.ReadAllText(entry.FullName) : null,
            StringComparer.Ordinal);

    internal string DatabaseName(string code) => prefix + code.Replace('-', '_');

    internal string PathOf(params string[] parts) => workspace.PathOf(parts);

    internal void AddMigration(string name, string up, string? down = null) =>
        workspace.WriteFile(
            $"database/tenant/migrations/{Driver}/{name}.sql",
            down is null ? up : $"-- +migrate Up\n{up}\n-- +migrate Down\n{down}\n");

    /// <summary>Runs a console command that must succeed, and returns its output.</summary>
    internal async Task<string> RunAsync(params string[] arguments)
    {
        var (exitCode, output) = await TryRunAsync(arguments).ConfigureAwait(false);
        Assert.True(exitCode == CommandExitCodes.Success, output);
        return output;
    }

    internal async Task<(int ExitCode, string Output)> TryRunAsync(params string[] arguments)
    {
        var output = new StringWriter();
        await using var lifetime = output.ConfigureAwait(false);
        return (await RunAsync(output, arguments).ConfigureAwait(false), output.ToString());
    }

    internal Task<int> RunAsync(TextWriter output, params string[] arguments) =>
        Define().CreateConsole(Root).RunAsync(arguments, output, output, input: null, Token);

    internal async Task CreateTenantsAsync(params string[] codes)
    {
        foreach (var code in codes)
            await RunAsync("tenant:create", code, $"--hostname={code}.example.com").ConfigureAwait(false);
    }

    /// <summary>Runs an action in the host of a console command.</summary>
    internal Task UseAsync(Func<IServiceProvider, Task> action, params IServiceProviderModule[] modules) =>
        ConsoleHost.RunAsync(Define(modules), Root, (services, _) => action(services), Token);

    internal static async Task InTenantAsync(IServiceProvider services, string code, Func<IServiceProvider, Task> action)
    {
        var tenant = await services.GetRequiredService<ITenantStore>().FindByCodeAsync(code, Token).ConfigureAwait(false);
        await services.GetRequiredService<ITenancy>().RunAsync(tenant!, action).ConfigureAwait(false);
    }

    internal ApplicationDefinition Define(IServiceProviderModule[]? modules = null) =>
        ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(Packages.All)
            .WithConfig(settings => Configure?.Invoke(settings))
            .WithProviders(() => [new TenancyServiceProvider(), new TestTypes(), .. Modules, .. modules ?? []]);

    public async ValueTask DisposeAsync()
    {
        workspace.Dispose();
        if (postgres is not null)
            await DropDatabasesAsync(postgres).ConfigureAwait(false);
    }

    private void AddStarterMigrations()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), "database", "migrations", Driver)))
            workspace.WriteFile($"database/migrations/{Driver}/{Path.GetFileName(file)}", File.ReadAllText(file));
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The names come from the server and have a generated prefix.")]
    private async Task DropDatabasesAsync(string server)
    {
        var connection = new NpgsqlConnection(server);
        await using var lifetime = connection.ConfigureAwait(false);
        await connection.OpenAsync(CancellationToken.None).ConfigureAwait(false);
        using var find = new NpgsqlCommand("select datname from pg_database where starts_with(datname, $1)", connection) { Parameters = { new() { Value = prefix } } };
        List<string> names = [];
        var reader = await find.ExecuteReaderAsync(CancellationToken.None).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false))
                names.Add(reader.GetString(0));
        }

        foreach (var name in names)
        {
            using var drop = new NpgsqlCommand($"drop database \"{name}\" with (force)", connection);
            await drop.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private string Environment()
    {
        var sample = File.ReadAllText(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), ".env.example"));
        var lines = sample + $"""


            APP_ENV=testing
            APP_NAME=Tenancy
            APP_KEY=base64:{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}
            APP_URL=https://admin.example.com
            QUEUE_CONNECTION=sync
            CACHE_STORE=array
            FILESYSTEM_DISK=local
            LOG_CHANNEL=null
            MAIL_MAILER=log
            RATE_LIMIT_PER_MINUTE=10000
            OTEL_ENABLED=false
            TENANCY_DB_PREFIX={prefix}
            TENANCY_CENTRAL_HOSTS=admin.example.com
            TENANCY_CACHE_SECONDS=0

            """;
        if (postgres is null)
            return lines + $"DB_CONNECTION=sqlite\nDB_DATABASE={workspace.PathOf("central.sqlite")}\nDB_JOURNAL_MODE=WAL\nDB_BUSY_TIMEOUT=10000\n";
        var settings = new NpgsqlConnectionStringBuilder(postgres);
        return lines + $"DB_HOST={settings.Host}\nDB_PORT={settings.Port}\nDB_DATABASE={settings.Database}\n"
            + $"DB_USERNAME={settings.Username}\nDB_PASSWORD={settings.Password}\nDB_REQUIRE_HISTORY_TRIGGERS=false\n";
    }

    private sealed class TestTypes : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            services.AddSingleton(new ApplicationAssembly(typeof(TenancyWorkspace).Assembly));
            services.AddSingleton<ILoggerProvider>(ErrorOutput.Instance);
            (services.LastOrDefault(static service => service.ServiceType == typeof(JobRegistry))?.ImplementationInstance as JobRegistry)?.Add(typeof(AddItemJob));
        }
    }
}
