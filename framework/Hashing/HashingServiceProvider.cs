using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Hashing.Drivers;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Hashing;

/// <summary>Registers password hashing drivers, the hash manager, and default hasher services.</summary>
public sealed class HashingServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(provider =>
            provider.GetService<ApplicationOptions>()?.Hashing ?? new HashingOptions());
        services.TryAddSingleton(provider =>
            new BcryptHasher(provider.GetRequiredService<HashingOptions>().Bcrypt));
        services.TryAddSingleton(provider =>
            new Argon2IHasher(provider.GetRequiredService<HashingOptions>().Argon));
        services.TryAddSingleton(provider =>
            new Argon2IdHasher(provider.GetRequiredService<HashingOptions>().Argon));
        services.TryAddSingleton<IHashManager>(provider => new HashManager(
            provider.GetRequiredService<HashingOptions>().Driver,
            [
                provider.GetRequiredService<BcryptHasher>(),
                provider.GetRequiredService<Argon2IHasher>(),
                provider.GetRequiredService<Argon2IdHasher>(),
            ]));
        services.TryAddSingleton<IHasher>(provider => provider.GetRequiredService<IHashManager>());
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        cancellationToken.ThrowIfCancellationRequested();
        _ = services.GetRequiredService<IHashManager>().Driver();
        return Task.CompletedTask;
    }
}
