using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Bootstrap.Console;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class DatabaseBootstrapCoverageTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MakeMigrationRefusesUninstalledValidDriverName()
    {
        var root = Directory.CreateTempSubdirectory("larasharp-mig-driver-").FullName;
        try
        {
            FileProtection.WriteOwnerOnly(Path.Combine(root, ".env"),
                "APP_NAME=TestApp\nAPP_ENV=local\nDB_CONNECTION=secret123\n",
                overwrite: true);
            var (code, _, err) = await RunAsync(Application.Configure().CreateConsole(root), "make:migration", "create_items");
            Assert.NotEqual(0, code);
            Assert.Equal("DB_CONNECTION names a driver that no installed package registers. Registered: pgsql, sqlite.", err.Trim());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MakeMigrationFallsBackToDefaultDriverWithoutEnvFile()
    {
        var root = Directory.CreateTempSubdirectory("larasharp-mig-empty-").FullName;
        try
        {
            var kernel = ApplicationDefinition.Create(typeof(object).Assembly)
                .WithPackages(Packages.All)
                .CreateConsole(root);
            var (code, stdout, stderr) = await RunAsync(kernel, "make:migration", "create_items");
            Assert.Equal(0, code);
            Assert.Contains("create_items.sql", stdout, StringComparison.Ordinal);
            Assert.Equal("", stderr);

            await File.WriteAllTextAsync(Path.Combine(root, ".env.example"), "APP_NAME=Sample\nAPP_ENV=local\nDB_CONNECTION=sqlite\n", Token);
            var (sampleCode, sampleOut, _) = await RunAsync(kernel, "make:migration", "create_sample_items");
            Assert.Equal(0, sampleCode);
            Assert.True(File.Exists(Path.Combine(root, "database", "migrations", "sqlite", sampleOut.Trim())));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(typeof(FileNotFoundException))]
    [InlineData(typeof(InvalidDataException))]
    [InlineData(typeof(FormatException))]
    [InlineData(typeof(ArgumentException))]
    public void InstalledDatabaseDriversSkipsProvidersThrowingSettingsErrors(Type exceptionType)
    {
        var definition = ApplicationDefinition.Create(typeof(object).Assembly)
            .WithPackages(Packages.All)
            .WithProviders(() => [new ThrowingProvider((Exception)Activator.CreateInstance(exceptionType, "bad setting")!)]);
        var (drivers, fallback) = InstalledDatabaseDrivers.Discover(definition);
        Assert.Contains("pgsql", drivers);
        Assert.Contains("sqlite", drivers);
        Assert.NotNull(fallback);
    }

    [Fact]
    public async Task AboutCommandDisplaysInstanceAndRejectsUnknownSection()
    {
        var root = Directory.CreateTempSubdirectory("larasharp-about-cov-").FullName;
        try
        {
            var envLines = string.Join("\n", DatabaseSettingsTests.BaseEnv(("APP_INSTANCE", "web-1")).Select(static pair => $"{pair.Key}={pair.Value}")) + "\n";
            FileProtection.WriteOwnerOnly(Path.Combine(root, ".env"), envLines, overwrite: true);
            var kernel = Application.Configure().CreateConsole(root);

            var (code, stdout, _) = await RunAsync(kernel, "about");
            Assert.Equal(0, code);
            Assert.Contains("instance: web-1", stdout, StringComparison.Ordinal);

            var (badCode, _, badErr) = await RunAsync(kernel, "about", "--only=bogus");
            Assert.NotEqual(0, badCode);
            Assert.NotEmpty(badErr);

            var (driversCode, driversOut, _) = await RunAsync(kernel, "about", "--only=drivers");
            Assert.Equal(0, driversCode);
            Assert.DoesNotContain("Environment:", driversOut, StringComparison.Ordinal);
            Assert.Contains("Drivers:", driversOut, StringComparison.Ordinal);

            var (jsonCode, jsonOut, _) = await RunAsync(kernel, "about", "--only=environment", "--json");
            Assert.Equal(0, jsonCode);
            Assert.Contains("\"instance\":\"web-1\"", jsonOut, StringComparison.Ordinal);
            Assert.DoesNotContain("\"drivers\"", jsonOut, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<(int Code, string Out, string Err)> RunAsync(ConsoleKernel kernel, params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await kernel.RunAsync(args, output, error, input: null, Token).ConfigureAwait(false);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class ThrowingProvider(Exception failure) : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => throw failure;
    }
}
