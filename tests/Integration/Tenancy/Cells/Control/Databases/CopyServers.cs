using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>The logins and the databases of one group of tests, on the PostgreSQL server of the integration tests and on the second one. The first test makes them.</summary>
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "The test runner needs a public fixture.")]
public sealed class CopyServers(SecondServer second) : IAsyncLifetime
{
    private readonly string suffix = RandomNumberGenerator.GetHexString(8, lowercase: true);
    private Task? start;

    internal CopyServer Here { get; private set; } = null!;

    internal CopyServer There { get; private set; } = null!;

    internal string Reader => $"reader_{suffix}";

    internal string Folder => Path.Combine(second.Folder, suffix);

    internal string Tools => second.Tools;

    internal string Dumps => Path.Combine(Folder, "dumps");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    /// <summary>Gets the PostgreSQL server of the integration tests, for a test that needs no case.</summary>
    internal async Task<CopyServer> GetHereAsync()
    {
        await (start ??= StartAsync()).ConfigureAwait(false);
        return Here;
    }

    /// <summary>Makes a case with a new database on one server and a name for the copy on the other or the same one.</summary>
    internal async Task<MoveCase> CreateAsync(bool between, bool isSmall = false, bool isBack = false)
    {
        await (start ??= StartAsync()).ConfigureAwait(false);
        // The second server does not wait for the disk, so a copy on one server is much faster there.
        var (from, to) = between && !isBack ? (Here, There) : (There, between ? Here : There);
        return await MoveCase.CreateAsync(this, from, to, isSmall ? from.Small : from.Rich).ConfigureAwait(false);
    }

    /// <summary>Makes a case between the servers with a database that is not a copy of a prepared one.</summary>
    /// <param name="template">The template and the options of the database.</param>
    internal async Task<MoveCase> CreateFromAsync(string template, bool isBack = false)
    {
        await (start ??= StartAsync()).ConfigureAwait(false);
        return await MoveCase.CreateAsync(this, isBack ? There : Here, isBack ? Here : There, template).ConfigureAwait(false);
    }

    /// <summary>Makes the part of the control tool as its commands get it.</summary>
    internal ServiceProvider CreateServices(string? tools = null, string? dumps = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(ControlSettings.From(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DB_CONNECTION"] = "pgsql",
            ["DB_HOST"] = "central",
            ["DB_PORT"] = "5432",
            ["DB_DATABASE"] = "central",
            ["DB_USERNAME"] = "central",
            ["DB_PASSWORD"] = "central",
            ["CONTROL_POSTGRES_TOOLS"] = tools ?? Tools,
            ["CONTROL_DUMP_FOLDER"] = dumps ?? Dumps,
        }));
        new DatabasesPart().Register(services);
        return services.BuildServiceProvider(validateScopes: true);
    }

    internal ITenantDatabaseCopy CreateCopy(string? tools = null, string? dumps = null) =>
        CreateServices(tools, dumps).GetRequiredService<ITenantDatabaseCopy>();

    public async ValueTask DisposeAsync()
    {
        if (start is null)
            return;
        foreach (var server in (CopyServer?[])[Here, There])
        {
            if (server is not null)
                await server.RemoveAsync(Reader).ConfigureAwait(false);
        }

        if (Directory.Exists(Folder))
            Directory.Delete(Folder, recursive: true);
    }

    private async Task StartAsync()
    {
        Directory.CreateDirectory(Dumps);
        There = new CopyServer(await second.GetAddressAsync().ConfigureAwait(false), $"there_{suffix}");
        Here = new CopyServer(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, $"here_{suffix}");
        await Task.WhenAll(Here.PrepareAsync(Reader), There.PrepareAsync(Reader)).ConfigureAwait(false);
    }
}
