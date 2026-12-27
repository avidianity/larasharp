using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Hashing.Drivers;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
            var hashing = provider.GetService<HashingOptions>();
            var resolved = options.Verify is null && hashing is not null
                ? options with { Verify = hashing.Verify }
                : options;
            return new BcryptHasher(resolved);
        });
    }
}
