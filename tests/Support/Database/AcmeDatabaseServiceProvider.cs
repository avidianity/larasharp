using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Tests.Support.Database;

/// <summary>Registers the <c>acme</c> driver as a package of a third party does.</summary>
/// <param name="canStart">Without it, the package fails when something starts the application.</param>
internal sealed class AcmeDatabaseServiceProvider(bool canStart = false) : IServiceProviderModule
{
    public void Register(IServiceCollection services) => services.AddDatabaseDriver<AcmeDatabaseDriver>(AcmeDatabaseDriver.DriverName);

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        canStart ? Task.CompletedTask : throw new InvalidOperationException("A database command must not start the application.");
}
