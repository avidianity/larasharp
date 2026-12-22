using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.App.Providers;

internal sealed class AppServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services) => ArgumentNullException.ThrowIfNull(services);

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
