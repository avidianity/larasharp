using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Drivers;

/// <summary>The driver package gives a data source only for a central PostgreSQL database, so an application can register its own beside another one.</summary>
public sealed class PostgresDataSourceTests
{
    private const string Sqlite = "DB_CONNECTION=sqlite\nDB_DATABASE=app.sqlite";
    private const string Postgres = "DB_CONNECTION=pgsql\nDB_HOST=primary\nDB_DATABASE=app\nDB_USERNAME=app\nDB_PASSWORD=secret";
    private const string NoDatabase = "DB_PASSWORD=change-me";

    [Theory]
    [InlineData(Sqlite, false)]
    [InlineData(Sqlite, true)]
    [InlineData(NoDatabase, false)]
    [InlineData(NoDatabase, true)]
    public async Task TheApplicationGetsItsOwnDataSource(string environment, bool onlyWhenMissing)
    {
        var services = Register(environment);
        if (onlyWhenMissing)
            services.AddNpgsqlDataSource("Host=reports");
        else
            services.AddSingleton(static _ => NpgsqlDataSource.Create("Host=reports"));
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(true);
        Assert.Equal("Host=reports", provider.GetRequiredService<NpgsqlDataSource>().ConnectionString);
        Assert.Single(provider.GetServices<NpgsqlDataSource>());
    }

    [Theory]
    [InlineData(Sqlite)]
    [InlineData(NoDatabase)]
    public void WithoutACentralPostgresDatabaseThereIsNone(string environment) =>
        Assert.DoesNotContain(Register(environment), static service => service.ServiceType == typeof(NpgsqlDataSource));

    /// <summary>Code that asks for the data source expects the central database.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACentralPostgresDatabaseGivesItsDataSource(bool before)
    {
        var services = new ServiceCollection();
        if (before)
            services.AddNpgsqlDataSource("Host=reports");
        Register(Postgres, services);
        if (!before)
            services.AddNpgsqlDataSource("Host=reports");
        Assert.Contains("Host=primary", await ReadAsync(services), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APackageThatReplacesTheDataSourceKeepsIt(bool replaces)
    {
        var services = new ServiceCollection();
        services.AddSingleton(CodeSettingsTests.Load(Postgres));
        new PostgresDatabaseServiceProvider().Register(services);
        ProviderRegistry.FinishRegistration(services);
        var reports = ServiceDescriptor.Singleton(static _ => NpgsqlDataSource.Create("Host=reports"));
        _ = replaces ? services.Replace(reports) : services.Add(reports);
        new PostgresDatabaseServiceProvider().Register(services);
        ProviderRegistry.FinishRegistration(services);
        Assert.Equal("Host=reports", await ReadAsync(services));
    }

    private static async Task<string> ReadAsync(ServiceCollection services)
    {
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);
        return provider.GetRequiredService<NpgsqlDataSource>().ConnectionString;
    }

    private static ServiceCollection Register(string environment, ServiceCollection? services = null)
    {
        services ??= [];
        FrameworkProviders.Register(services, CodeSettingsTests.Load(environment), Application.Configure(), []);
        return services;
    }
}
