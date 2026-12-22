using Larasharp.Framework.Logging.Contracts;

namespace Larasharp.Framework.Logging;

/// <summary>DI registration helpers for custom log drivers and listeners.</summary>
public static class LoggingExtensions
{
    public static IServiceCollection AddLogDriver<TDriver>(this IServiceCollection services, string channel)
        where TDriver : class, ILogDriver
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        services.AddKeyedSingleton<ILogDriver, TDriver>(channel);
        return services;
    }

    public static IServiceCollection AddLogListener<TListener>(this IServiceCollection services)
        where TListener : class, ILogListener
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ILogListener, TListener>();
        return services;
    }

    public static IServiceCollection AddLogListener(
        this IServiceCollection services,
        Func<LogEntry, CancellationToken, ValueTask> handler)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(handler);
        services.AddSingleton<ILogListener>(new DelegateListener(handler));
        return services;
    }

    private sealed class DelegateListener(Func<LogEntry, CancellationToken, ValueTask> handler) : ILogListener
    {
        public ValueTask OnLoggedAsync(LogEntry entry, CancellationToken cancellationToken = default) =>
            handler(entry, cancellationToken);
    }
}
