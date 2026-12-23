using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.App.Providers;

internal sealed class AppServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        // Register application services with `services.AddScoped<IService, Service>()`.
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
