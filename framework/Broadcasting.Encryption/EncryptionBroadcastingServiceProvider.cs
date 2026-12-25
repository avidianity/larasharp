using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Registers payload encryption for <c>private-encrypted-*</c> channels.</summary>
public sealed class EncryptionBroadcastingServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IBroadcastEncrypter>(static provider => new BroadcastEncrypter(
            provider.GetRequiredService<ApplicationOptions>().Broadcast.EncryptionMasterKey,
            provider.GetService<IIsolationScope>()));
    }
}
