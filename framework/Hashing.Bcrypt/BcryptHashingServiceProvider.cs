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
        services.TryAddKeyedSingleton<IHasher>("bcrypt", static (provider, _) =>
            new BcryptHasher(provider.GetRequiredService<HashingOptions>().Bcrypt));
    }
}
