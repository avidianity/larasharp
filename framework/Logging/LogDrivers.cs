using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging.Drivers;

namespace Larasharp.Framework.Logging;

internal static class LogDrivers
{
    internal static ILogDriver Create(
        string name, LogOptions options, LogFiles files, ILogger? exporter, Func<string, ILogDriver>? resolve = null) =>
        TryCreateBuiltIn(name, options, files)
        ?? CreateComposite(name, options, files, exporter, resolve);

    private static ILogDriver? TryCreateBuiltIn(string name, LogOptions options, LogFiles files) => name switch
    {
        "daily" or "single" => new FileLogDriver(files, name == "daily", options.DailyDays),
        "stderr" => new StreamLogDriver(System.Console.Error),
        "stdout" => new StreamLogDriver(System.Console.Out),
        "null" => NullLogDriver.Instance,
        _ => null,
    };

    private static ILogDriver CreateComposite(
        string name, LogOptions options, LogFiles files, ILogger? exporter, Func<string, ILogDriver>? resolve) => name switch
    {
        "otel" or "opentelemetry" => new OpenTelemetryLogDriver(exporter ?? throw new InvalidOperationException("Missing telemetry exporter.")),
        "stack" => new StackLogDriver(options, resolve ?? (target => Create(target, options, files, exporter))),
        _ => throw new InvalidOperationException($"Resolve the '{name}' channel through the logging service provider."),
    };
}
