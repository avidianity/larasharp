using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Console;

/// <summary>Records command spans and metrics.</summary>
public static class ConsoleTelemetry
{
    /// <summary>Identifies the command telemetry source.</summary>
    public const string SourceName = "Larasharp.Console";

    private static readonly ActivitySource TraceSource = new(SourceName);
    private static readonly Meter Metrics = new(SourceName);

    /// <summary>Records the duration and outcome of a command.</summary>
    public static Task<int> ExecuteAsync(string commandName, Func<Task<int>> run) =>
        ExecuteAsync(commandName, null, run);

    /// <summary>Records a span for a bounded command and completion metrics for every command.</summary>
    public static async Task<int> ExecuteAsync(string commandName, Arguments? arguments, Func<Task<int>> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var started = Stopwatch.GetTimestamp();
        using var activity = RunsContinuously(commandName, arguments)
            ? null
            : TraceSource.StartActivity($"console.command {commandName}", ActivityKind.Internal);
        activity?.SetTag("console.command", commandName);
        var tags = new TagList { { "console.command", commandName } };
        try
        {
            var exitCode = await run().ConfigureAwait(false);
            activity?.SetTag("console.exit_code", exitCode);
            RecordCompletion(tags, started, exitCode != CommandExitCodes.Success);
            if (exitCode != CommandExitCodes.Success)
                activity?.SetStatus(ActivityStatusCode.Error, $"Command exited with code {exitCode}.");
            return exitCode;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            RecordCompletion(tags, started, failed: true);
            activity?.SetStatus(ActivityStatusCode.Error, error.Message);
            activity?.SetTag("error.type", error.GetType().FullName);
            throw;
        }
    }

    private static bool RunsContinuously(string command, Arguments? arguments) => command switch
    {
        "serve" or "schedule:work" => true,
        "queue:work" => arguments is null || !(arguments.Has("once") || arguments.Has("stop-when-empty")
            || HasLimit(arguments.Get("max-jobs")) || HasLimit(arguments.Get("max-time"))),
        _ => false,
    };

    private static bool HasLimit(string? value) =>
        int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var limit)
        && limit > 0;

    private static void RecordCompletion(TagList tags, long started, bool failed)
    {
        Executed.Add(1, tags);
        if (failed)
            Failed.Add(1, tags);
        Duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, tags);
    }

    private static readonly Counter<long> Executed = Metrics.CreateCounter<long>("console.commands.executed", "{command}");
    private static readonly Counter<long> Failed = Metrics.CreateCounter<long>("console.commands.failed", "{command}");
    private static readonly Histogram<double> Duration = Metrics.CreateHistogram<double>("console.command.duration", "ms", "Console command duration.");
}
