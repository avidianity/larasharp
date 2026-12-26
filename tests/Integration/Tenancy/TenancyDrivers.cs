using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

[assembly: AssemblyFixture(typeof(DatabaseTemplates))]

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Runs a test on a new central database of the given driver.</summary>
internal static class TenancyDrivers
{
    private static string Server => Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!;

    /// <summary>On PostgreSQL, the test gets a copy of what the install command and the migrations left.</summary>
    internal static Task RunAsync(
        string driver, Func<TenancyWorkspace, Task> test, string? environment = null, params IServiceProviderModule[] modules) => driver == "sqlite"
        ? RunInstalledAsync(driver, test, environment, modules)
        : RunCopyAsync("tenancy", static url => TenancyWorkspace.CreateAsync(url), test, environment, modules);

    /// <summary>The application of the test installs the package itself, for tests of the installation.</summary>
    internal static async Task RunInstalledAsync(
        string driver, Func<TenancyWorkspace, Task> test, string? environment = null, params IServiceProviderModule[] modules)
    {
        if (driver == "sqlite")
            await RunOnAsync(null).ConfigureAwait(false);
        else
            await TemplateDatabase.RunFreshAsync(Server, RunOnAsync, TenancyWorkspace.Token).ConfigureAwait(false);

        async Task RunOnAsync(string? postgres)
        {
            var workspace = await TenancyWorkspace.CreateAsync(postgres, environment, modules).ConfigureAwait(false);
            await using var lifetime = workspace.ConfigureAwait(false);
            await test(workspace).ConfigureAwait(false);
        }
    }

    /// <summary>Runs a test on a copy of the database and the SQL files that <paramref name="install"/> leaves. It runs once for each kind.</summary>
    internal static async Task RunCopyAsync(
        string kind,
        Func<string, Task<TenancyWorkspace>> install,
        Func<TenancyWorkspace, Task> test,
        string? environment,
        IServiceProviderModule[] modules)
    {
        var template = await DatabaseTemplates.GetAsync(Server, kind, async url =>
        {
            var installed = await install(url).ConfigureAwait(false);
            await using var lifetime = installed.ConfigureAwait(false);
            return installed.ReadDatabaseFolder();
        }).ConfigureAwait(false);
        await TemplateDatabase.RunCopyAsync(Server, template, async url =>
        {
            var workspace = TenancyWorkspace.Open(url, template, environment, modules);
            await using var lifetime = workspace.ConfigureAwait(false);
            await test(workspace).ConfigureAwait(false);
        }, TenancyWorkspace.Token).ConfigureAwait(false);
    }
}
