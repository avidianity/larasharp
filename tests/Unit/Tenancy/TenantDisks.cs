using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

/// <summary>Runs a test with the storage disks of tenants, for any FILESYSTEM_URL.</summary>
internal static class TenantDisks
{
    internal static async Task RunAsync(
        string configured, string environment, ITenantStore store, IFilesystemDriver driver, Func<IServiceProvider, Task> test)
    {
        using var fixture = new Fixture();
        var values = await File.ReadAllTextAsync(fixture.PathName, TestContext.Current.CancellationToken).ConfigureAwait(true);
        await File.WriteAllTextAsync(
            fixture.PathName,
            values.Replace("FILESYSTEM_URL=https://localhost/files/", "FILESYSTEM_URL=" + configured, StringComparison.Ordinal)
                + $"\nAPP_URL=https://app.example.com\nTENANCY_CENTRAL_HOSTS=admin.example.com\n{environment}\n",
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        var services = TenancyServices.Build(configure: collection =>
        {
            collection.AddSingleton(ApplicationOptions.Load(fixture.PathName));
            collection.AddSingleton<Clock>();
            new FilesystemServiceProvider().Register(collection);
            collection.AddKeyedSingleton("local", driver);
            collection.AddKeyedSingleton("other disk", driver);
        }, store: store);
        await using var lifetime = services.ConfigureAwait(true);
        await test(services).ConfigureAwait(true);
    }
}
