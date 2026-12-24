using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Runs the commands that read the routes without any configuration or database.</summary>
public sealed class TenantContractTests
{
    [Fact]
    public async Task RouteAndContractCommandsWorkWithTheTenancyPackage()
    {
        var workspace = await TenancyWorkspace.CreateAsync();
        await using var lifetime = workspace.ConfigureAwait(true);
        var contract = workspace.PathOf("contract.json");

        await workspace.RunAsync("route:list");
        await workspace.RunAsync("contract:generate", contract);

        Assert.Contains("\"openapi\"", await File.ReadAllTextAsync(contract, TenancyWorkspace.Token), StringComparison.Ordinal);
        await workspace.RunAsync("contract:check", "--snapshot", contract);
    }
}
