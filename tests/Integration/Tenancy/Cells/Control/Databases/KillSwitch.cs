using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>
/// Ends a step before one of its SQL commands, and lets no later command of the step run, not even one that cleans up.
/// The connections then close, so PostgreSQL sees the same as after the death of the process.
/// </summary>
internal sealed class KillSwitch
{
    private static readonly AsyncLocal<KillSwitch?> Current = new();
    private static readonly ActivityListener Listener = Listen();
    private int left;

    private KillSwitch(int commands) => left = commands;

    /// <summary>Runs a step that dies after some commands. Returns false when it died, and true when it ended before.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A dead step can fail in any way.")]
    internal static async Task<bool> SurvivesAsync(int commands, Func<Task> step)
    {
        ArgumentNullException.ThrowIfNull(Listener);
        var kill = new KillSwitch(commands);
        Current.Value = kill;
        try
        {
            await step().ConfigureAwait(false);
            return true;
        }
        catch (Exception) when (kill.left < 0)
        {
            return false;
        }
        finally
        {
            Current.Value = null;
        }
    }

    /// <summary>Lets a step die before each of its commands, or only before some of them, and then lets it end. Returns the number of its commands.</summary>
    internal static async Task<int> RepeatAsync(Func<Task> step, int stride, Func<Task> assert)
    {
        var commands = 0;
        while (!await SurvivesAsync(commands, step).ConfigureAwait(false))
        {
            await assert().ConfigureAwait(false);
            commands += stride;
        }

        return commands;
    }

    private static ActivityListener Listen()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "Npgsql",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => Current.Value is null ? ActivitySamplingResult.None : ActivitySamplingResult.AllData,
            ActivityStarted = static _ => Current.Value?.Count(),
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private void Count()
    {
        if (Interlocked.Decrement(ref left) < 0)
            throw new IOException("The process is dead.");
    }
}
