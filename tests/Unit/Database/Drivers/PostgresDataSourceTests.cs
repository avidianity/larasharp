using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Drivers;

/// <summary>The driver package gives a data source only for a central PostgreSQL database, so an application can register its own beside another one.</summary>
public sealed class PostgresDataSourceTests
{
    private const string Sqlite = "DB_CONNECTION=sqlite\nDB_DATABASE=app.sqlite";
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
            services.TryAddSingleton(static _ => NpgsqlDataSource.Create("Host=reports"));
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

    [Fact]
    public async Task ACentralPostgresDatabaseGivesItsDataSource()
    {
        var provider = Register("DB_CONNECTION=pgsql\nDB_HOST=primary\nDB_DATABASE=app\nDB_USERNAME=app\nDB_PASSWORD=secret").BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(true);
        Assert.Contains("Host=primary", provider.GetRequiredService<NpgsqlDataSource>().ConnectionString, StringComparison.Ordinal);
    }

    private static ServiceCollection Register(string environment)
    {
        var services = new ServiceCollection();
        FrameworkProviders.Register(services, CodeSettingsTests.Load(environment), Application.Configure(), []);
        return services;
    }
}
