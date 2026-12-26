using Larasharp.Framework.Console;
using Larasharp.Framework.Scheduling.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Scheduling;

/// <summary>Runs a scheduled command in the console of the application, and turns another exit code than 0 into a failed task.</summary>
internal sealed class ScheduledCommandRunner : IScheduledCommandRunner
{
    public async Task RunAsync(string command, IReadOnlyList<string> arguments, IServiceProvider services, CancellationToken cancellationToken)
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = await services.GetRequiredService<ConsoleCommandRunner>()
            .ExecuteAsync(command, arguments, services, TextWriter.Null, error, input: null, cancellationToken).ConfigureAwait(false);
        if (exitCode == CommandExitCodes.Success)
            return;
        var details = error.ToString().Trim();
        var message = details.Length > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Scheduled command '{command}' exited with code {exitCode}: {details}")
            : string.Create(CultureInfo.InvariantCulture, $"Scheduled command '{command}' exited with code {exitCode}.");
        throw new InvalidOperationException(message);
    }
}
