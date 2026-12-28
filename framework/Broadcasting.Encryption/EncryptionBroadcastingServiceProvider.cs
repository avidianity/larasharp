using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Broadcasting.EncryptionBroadcastingServiceProvider>]

namespace Larasharp.Framework.Broadcasting;

/// <summary>Registers payload encryption for <c>private-encrypted-*</c> channels.</summary>
public sealed class EncryptionBroadcastingServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IBroadcastEncrypter>(static provider => new BroadcastEncrypter(
            provider.GetService<BroadcastOptions>()?.EncryptionMasterKey,
            provider.GetService<IIsolationScope>()));
    }
}
