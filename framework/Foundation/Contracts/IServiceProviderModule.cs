namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Register bindings before the container is built. Boot after all bindings exist.</summary>
public interface IServiceProviderModule
{
    void Register(IServiceCollection services);

    Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) => Task.CompletedTask;

    Task BootedAsync(IServiceProvider services, CancellationToken cancellationToken) => Task.CompletedTask;

    Task StopAsync(IServiceProvider services, CancellationToken cancellationToken) => Task.CompletedTask;
}
