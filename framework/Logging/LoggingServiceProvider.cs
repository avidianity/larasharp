using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Telemetry;

namespace Larasharp.Framework.Logging;

public sealed class LoggingServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.AddLogging(builder => builder.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning));
        services.AddSingleton(provider => new LogFiles(
            Path.Combine(provider.GetRequiredService<IHostEnvironment>().ContentRootPath, "storage", "logs"),
            provider.GetRequiredService<Clock>()));
        services.AddScoped(provider => new Log(provider.GetRequiredService<ApplicationOptions>().Log,
            provider.GetRequiredService<Clock>(), provider.GetRequiredService<LogFiles>(), new LogContext(
                provider.GetRequiredService<IHttpContextAccessor>().HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N"),
                typeof(LoggingServiceProvider).Assembly.GetName().Version!.ToString(3), "", null),
            provider.GetRequiredService<TelemetryProvider>().Logger));
    }
}
