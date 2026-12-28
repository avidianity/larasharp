using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Hashing.Drivers;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Hashing.BcryptHashingServiceProvider>]

namespace Larasharp.Framework.Hashing;

/// <summary>Registers the <c>bcrypt</c> hash driver.</summary>
public sealed class BcryptHashingServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<BcryptOptions>(static _ => { });
        services.TryAddSingleton(new DefaultHashDriver("bcrypt"));
        services.TryAddKeyedSingleton<IHasher>("bcrypt", static (provider, _) =>
        {
            var options = provider.GetService<BcryptOptions>() ?? new BcryptOptions();
            return new BcryptHasher(options with { Verify = HashingOptions.ResolveVerify(provider, options.Verify) });
        });
    }
}
