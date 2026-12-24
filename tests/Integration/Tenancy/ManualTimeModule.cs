using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Http;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Gives an application a clock that the test moves.</summary>
internal sealed class ManualTimeModule : IServiceProviderModule
{
    internal ManualTime Clock { get; } = new();

    public void Register(IServiceCollection services) => services.AddSingleton<TimeProvider>(Clock);
}
