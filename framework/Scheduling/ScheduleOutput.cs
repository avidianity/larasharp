using Larasharp.Framework.Console;

namespace Larasharp.Framework.Scheduling;

/// <summary>Carries the command's error writer into parallel scopes and sub-minute ticks.</summary>
internal sealed class ScheduleOutput : IDisposable
{
    private static readonly AsyncLocal<Target?> Current = new();
    private readonly Target? previous = Current.Value;
    private sealed record Target(TextWriter Writer, string? Scope);

    internal ScheduleOutput(TextWriter? error = null, string? scope = null)
    {
        Current.Value = new Target(error ?? previous?.Writer ?? TextWriter.Null, scope);
    }

    public void Dispose() => Current.Value = previous;

    internal static string Label(string name, string? scope) =>
        ConsoleText.SingleLine(scope is null ? name : $"{name} for {scope}");

    internal static Task FailedAsync(ScheduledJob job, string? scope = null)
    {
        if (Current.Value is not { } output)
            return Task.CompletedTask;
        var name = Label(job.CommandName ?? job.Name, scope ?? output.Scope);
        return output.Writer.WriteLineAsync($"Scheduled task {name} failed.");
    }
}
