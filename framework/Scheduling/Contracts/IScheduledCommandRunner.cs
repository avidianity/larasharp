namespace Larasharp.Framework.Scheduling.Contracts;

/// <summary>Executes console commands triggered by <see cref="Schedule.Command"/>.</summary>
public interface IScheduledCommandRunner
{
    /// <summary>Runs the named command with optional arguments.</summary>
    /// <param name="command">The command name.</param>
    /// <param name="arguments">The raw CLI arguments.</param>
    /// <param name="services">The scoped service provider.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the command finishes.</returns>
    Task RunAsync(string command, IReadOnlyList<string> arguments, IServiceProvider services, CancellationToken cancellationToken);
}
