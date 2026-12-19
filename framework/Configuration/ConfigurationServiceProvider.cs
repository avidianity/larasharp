using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Configuration;

public sealed class ConfigurationServiceProvider(ApplicationOptions options) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.AddSingleton(options);
        services.AddSingleton(options.App);
        services.AddSingleton(options.Database);
        services.AddSingleton(options.Queue);
        services.AddSingleton(options.Cache);
        services.AddSingleton(options.Storage);
        services.AddSingleton(options.Mail);
        services.AddSingleton(options.Log);
        services.AddSingleton(options.RateLimits);
        services.AddSingleton(options.Telemetry);
    }
}
