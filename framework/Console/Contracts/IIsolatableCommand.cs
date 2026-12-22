namespace Larasharp.Framework.Console.Contracts;

/// <summary>Marks a console command as isolatable via the automatic <c>--isolated</c> option.</summary>
public interface IIsolatableCommand : ICommand
{
    /// <summary>Gets the unique lock key segment used to prevent overlapping executions.</summary>
    string IsolationLockKey => GetType().FullName ?? GetType().Name;

    /// <summary>Gets how long the isolation lock lasts if not explicitly released.</summary>
    TimeSpan IsolationLockExpiresAfter => TimeSpan.FromHours(1);

    /// <summary>Gets the exit code returned when another isolated instance already holds the lock.</summary>
    int IsolationExitCode => CommandExitCodes.Success;
}
