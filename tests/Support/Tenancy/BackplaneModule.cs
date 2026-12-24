using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Connects the WebSocket servers of one test through the same backplane.</summary>
internal sealed class BackplaneModule(IBroadcastBackplane backplane) : IServiceProviderModule
{
    public void Register(IServiceCollection services) => services.AddSingleton(backplane);
}
