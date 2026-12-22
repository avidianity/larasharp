using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Process.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Process;

/// <summary>Registers the process runner and factory services.</summary>
public sealed class ProcessServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IProcessRunner, SystemProcessRunner>();
        services.TryAddSingleton<IProcessFactory, ProcessFactory>();
    }
}
