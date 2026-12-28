using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Hashing.Drivers;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Hashing.Argon2HashingServiceProvider>]

namespace Larasharp.Framework.Hashing;

/// <summary>Registers the <c>argon2id</c> hash driver, and the <c>argon</c> driver with its other name <c>argon2i</c>.</summary>
public sealed class Argon2HashingServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<ArgonOptions>(static _ => { });
        services.TryAddKeyedSingleton<IHasher>("argon", static (provider, _) =>
            new Argon2IHasher(ResolveOptions(provider)));
        services.TryAddKeyedSingleton("argon2i", static (provider, _) =>
            provider.GetRequiredKeyedService<IHasher>("argon"));
        services.TryAddKeyedSingleton<IHasher>("argon2id", static (provider, _) =>
            new Argon2IdHasher(ResolveOptions(provider)));
    }

    private static ArgonOptions ResolveOptions(IServiceProvider provider)
    {
        var options = provider.GetService<ArgonOptions>() ?? new ArgonOptions();
        return options with { Verify = HashingOptions.ResolveVerify(provider, options.Verify) };
    }
}
