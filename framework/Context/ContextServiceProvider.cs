using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Context;

/// <summary>Registers the singleton async-flow-isolated <see cref="IContextRepository"/>.</summary>
public sealed class ContextServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTelemetrySource(ContextTelemetry.SourceName);
        services.TryAddSingleton<IContextRepository, ContextRepository>();
    }
}
