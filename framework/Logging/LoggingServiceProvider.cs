using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Logging.Commands;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Logging.Drivers;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Reflection;

namespace Larasharp.Framework.Logging;

public sealed class LoggingServiceProvider : IServiceProviderModule, ICommandProvider
{
    private static readonly string ApplicationVersion =
        (Assembly.GetEntryAssembly()?.GetName().Version ?? typeof(LoggingServiceProvider).Assembly.GetName().Version!).ToString(3);

    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(PailCommand)];

    public void Register(IServiceCollection services)
    {
        services.AddDriverSetting<ILogDriver>("LOG_CHANNEL");
        services.AddDriverSetting<ILogDriver>("LOG_STACK", list: true);
        services.AddSettings<LogOptions>();
        services.AddKeyedSingleton<IExceptionReportSink, ExceptionLogSink>(typeof(IExceptionReportSink));
        services.AddLogging(builder => builder.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning));
        services.AddSingleton(provider =>
        {
            var log = provider.GetRequiredService<LogOptions>();
            return new LogFiles(
                Path.Combine(provider.GetRequiredService<IHostEnvironment>().ContentRootPath, "storage", "logs"),
                provider.GetRequiredService<Clock>(),
                UsesSingleFile(log));
        });
        foreach (var name in LogOptions.BuiltInChannels)
            services.TryAddKeyedSingleton<ILogDriver>(name, (provider, _) => LogDrivers.Create(name,
                provider.GetRequiredService<LogOptions>(), provider.GetRequiredService<LogFiles>(), null));
        DeliveryClient.Register(services, "slack");
        services.TryAddKeyedSingleton<ILogDriver>("slack", (provider, _) => new SlackLogDriver(
            provider.GetRequiredKeyedService<HttpClient>("slack"),
            provider.GetRequiredService<LogOptions>().SlackWebhook ?? throw new InvalidOperationException("LOG_SLACK_WEBHOOK_URL")));
        services.TryAddKeyedSingleton<ILogDriver>("stack", (provider, _) => new StackLogDriver(
            provider.GetRequiredService<LogOptions>(), provider.GetRequiredKeyedService<ILogDriver>));
        services.AddScoped(provider => new Log(provider.GetRequiredService<LogOptions>(),
            provider.GetRequiredService<Clock>(), new LogContext(
                provider.GetService<IHttpContextAccessor>()?.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N"),
                ApplicationVersion, "", null),
            provider.GetRequiredKeyedService<ILogDriver>,
            provider.GetKeyedService<ILogDriver>,
            provider.GetServices<ILogListener>(),
            provider.GetService<IContextRepository>()));
        services.TryAddScoped<IStructuredLog>(provider => provider.GetRequiredService<Log>());
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Start measuring the shared shutdown allowance even if the first failure occurs late in shutdown.
        _ = services.GetRequiredKeyedService<IExceptionReportSink>(typeof(IExceptionReportSink));
        var options = services.GetRequiredService<LogOptions>();
        var active = options.Channel == "stack"
            ? options.Stack.Append(options.Channel)
            : [options.Channel];
        foreach (var name in active)
            _ = services.GetRequiredKeyedService<ILogDriver>(name);
        return Task.CompletedTask;
    }

    private static bool UsesSingleFile(LogOptions options) =>
        options.Channel == "single"
        || (options.Channel == "stack"
            && options.Stack.Contains("single", StringComparer.Ordinal)
            && !options.Stack.Contains("daily", StringComparer.Ordinal));
}
