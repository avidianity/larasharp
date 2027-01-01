using System.Xml.Linq;
using Larasharp.Installer;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Installer;

public sealed class InstallerPackageTests
{
    [Theory]
    [InlineData("postgres", "Larasharp.Database.Postgres")]
    [InlineData("sqlite", "Larasharp.Database.Sqlite")]
    [InlineData("none", null)]
    public async Task InstallsOnlySelectedDrivers(string database, string? provider)
    {
        using var workspace = new TempWorkspace();
        foreach (var cache in InstallerOptions.Caches)
        foreach (var queue in InstallerOptions.Queues)
        {
            var options = new InstallerOptions { Database = database, Cache = cache, Queue = queue };
            if (provider is null && (cache == "database" || queue == "database"))
            {
                var error = Assert.Throws<InvalidDataException>(() => InstallerValidator.ValidateCompatibility(options));
                Assert.Contains("--database sqlite", error.Message, StringComparison.Ordinal);
                continue;
            }
            await VerifyProject(workspace, options, provider);
        }
    }

    private static async Task VerifyProject(TempWorkspace workspace, InstallerOptions options, string? provider)
    {
        var cache = options.Cache;
        var queue = options.Queue;
        var root = workspace.PathOf($"{cache}-{queue}");
        await ProjectScaffolder.ScaffoldAsync(root, "Shop", options).ConfigureAwait(false);
        var expected = new List<string> { "Larasharp.Bootstrap", "Larasharp.Authentication.Jwt", "Larasharp.Hashing.Bcrypt" };
        if (provider is not null)
            expected.Add(provider);
        if (cache != "array")
            expected.Add(cache == "database" ? "Larasharp.Cache.Database" : "Larasharp.Cache.Redis");
        if (queue != "sync")
            expected.Add(queue == "database" ? "Larasharp.Queue.Database" : "Larasharp.Queue.Redis");
        if (queue == "redis" && provider is not null)
            expected.Add("Larasharp.Queue.Database");
        if (provider is null)
        {
            Assert.False(Directory.Exists(Path.Combine(root, "database", "migrations")));
            var config = await File.ReadAllTextAsync(Path.Combine(root, "config", "DatabaseConfig.cs"), TestContext.Current.CancellationToken).ConfigureAwait(false);
            Assert.DoesNotContain("pgsql", config, StringComparison.Ordinal);
        }
        var app = XDocument.Load(Path.Combine(root, "app", "Shop.App.csproj"));
        Assert.Equal("Shop.Host", Assert.Single(app.Descendants("AssemblyName")).Value);
        var versions = XDocument.Load(Path.Combine(root, "Directory.Packages.props"));
        var tests = XDocument.Load(Path.Combine(root, "tests", "Shop.Tests.csproj"));
        Assert.Equal(expected, Packages(app, "PackageReference"));
        Assert.Equal(expected.Concat(["Larasharp.Testing", "Larasharp.Testing.Runner", "xunit.v3"]), Packages(versions, "PackageVersion"));
        Assert.Equal(["xunit.v3", "Larasharp.Testing", "Larasharp.Testing.Runner"], Packages(tests, "PackageReference"));
        Assert.Contains(".larasharp/", await File.ReadAllTextAsync(Path.Combine(root, ".gitignore"), TestContext.Current.CancellationToken).ConfigureAwait(false), StringComparison.Ordinal);
        Assert.Contains("Microsoft.Testing.Platform", await File.ReadAllTextAsync(Path.Combine(root, "global.json"), TestContext.Current.CancellationToken).ConfigureAwait(false), StringComparison.Ordinal);
        foreach (var file in new[] { ".env", ".env.example" })
        {
            var env = await File.ReadAllTextAsync(Path.Combine(root, file), TestContext.Current.CancellationToken).ConfigureAwait(false);
            Assert.DoesNotContain("ARGON_", env, StringComparison.Ordinal);
            Assert.DoesNotContain("PUSHER_", env, StringComparison.Ordinal);
            Assert.DoesNotContain("AZURE_", env, StringComparison.Ordinal);
            Assert.DoesNotContain("OTEL_", env, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RefusesAnUnmappedDriver()
    {
        var error = Assert.Throws<InvalidDataException>(() => ProjectTemplates.AppProject("Shop", new InstallerOptions { Queue = "unknown" }));
        Assert.Contains("QUEUE_CONNECTION=unknown", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InstallerCompilesTheConfigurationDriverTable()
    {
        var assembly = typeof(InstallerOptions).Assembly;
        Assert.NotNull(assembly.GetType("Larasharp.Framework.Configuration.DriverPackages"));
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), static name => name.Name == "Larasharp.Configuration");
    }

    private static IEnumerable<string?> Packages(XDocument document, string element) =>
        document.Descendants(element).Select(static item => (string?)item.Attribute("Include"));
}
