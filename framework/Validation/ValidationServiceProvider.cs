using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;

namespace Larasharp.Framework.Validation;

internal sealed class ValidationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        var messages = MessageCatalog.Load(AppContext.BaseDirectory);
        ValidationSetup.Apply(messages);
        services.AddSingleton(messages);
    }
}
