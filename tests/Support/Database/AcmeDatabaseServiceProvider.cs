using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Tests.Support.Database;

/// <summary>Registers the <c>acme</c> driver as a package of a third party does. It fails when something starts the application.</summary>
internal sealed class AcmeDatabaseServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services) => services.AddDatabaseDriver<AcmeDatabaseDriver>(AcmeDatabaseDriver.DriverName);

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A database command must not start the application.");
}
