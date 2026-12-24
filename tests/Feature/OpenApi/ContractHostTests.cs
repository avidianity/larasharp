using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database.Contracts;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Feature.OpenApi;

/// <summary>Builds the host that only reads the routes, which has no database, cache or queue.</summary>
public sealed class ContractHostTests
{
    [Fact]
    public async Task ServicesThatNeedTheDatabaseDoNotStopTheHostInDevelopment()
    {
        await using var app = ApplicationHost.Create(
            Application.Configure(),
            ["--environment", "Development"],
            new ApplicationBuilderOptions { Services = static services => services.AddScoped<Report>() });

        Assert.Equal("Development", app.Environment.EnvironmentName);
        Assert.Throws<InvalidOperationException>(() => app.Services.CreateScope().ServiceProvider.GetRequiredService<Report>());
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "The service container creates it.")]
    private sealed class Report(IDatabaseConnection connection)
    {
        public IDatabaseConnection Connection => connection;
    }
}
