using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Tenancy;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Runs a test on a new central database of the given driver.</summary>
internal static class TenancyDrivers
{
    internal const string Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.";

    internal static async Task RunAsync(
        string driver, Func<TenancyWorkspace, Task> test, string? environment = null, params IServiceProviderModule[] modules)
    {
        if (driver == "sqlite")
        {
            await RunOnAsync(null, test, environment, modules).ConfigureAwait(false);
            return;
        }

        await TemplateDatabase.RunFreshAsync(
            Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, url => RunOnAsync(url, test, environment, modules), TenancyWorkspace.Token).ConfigureAwait(false);
    }

    private static async Task RunOnAsync(string? postgres, Func<TenancyWorkspace, Task> test, string? environment, IServiceProviderModule[] modules)
    {
        var workspace = await TenancyWorkspace.CreateAsync(postgres, environment, modules).ConfigureAwait(false);
        await using var lifetime = workspace.ConfigureAwait(false);
        await test(workspace).ConfigureAwait(false);
    }
}
