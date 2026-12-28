using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Support.Bootstrap;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

public sealed class TenantCommandSettingsTests : IDisposable
{
    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("tenant settings ");

    public void Dispose() => workspace.Delete(true);

    /// <summary>A new application has no database password yet, and the first tenancy command must say so.</summary>
    [Fact]
    public async Task MissingDatabasePasswordIsNamed()
    {
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal) { ["DB_PASSWORD"] = "change-me" });
        using var output = new StringWriter();

        var exit = await ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithPackages(static () => [.. Packages.All(), new TenancyServiceProvider()])
            .CreateConsole(workspace.FullName)
            .RunAsync(["tenant:list"], output, output, input: null, TestContext.Current.CancellationToken);

        Assert.NotEqual(0, exit);
        Assert.Equal("DB_PASSWORD still has the value of the example file.", output.ToString().Trim());
    }
}
