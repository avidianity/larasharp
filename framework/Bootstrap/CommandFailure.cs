using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using System.Text;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Reports command failures while the host is alive, or shows message-free frames if startup failed.</summary>
internal static class CommandFailure
{
    internal static bool ShouldHandle(Exception error, CancellationToken cancellationToken) =>
        error is not OutOfMemoryException && (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested);

    internal static async Task<int> RunAsync(Func<Task<int>> run, CancellationToken cancellationToken)
    {
        try
        {
            return await run().ConfigureAwait(false);
        }
        catch (Exception error) when (ShouldHandle(error, cancellationToken))
        {
            if (IsSafe(error) && error is CommandFailedException or InvalidDataException)
                throw;
            throw IsSafe(error) ? SettingsError.From(error) : new InvalidDataException(StartupDetails(error), error);
        }
    }

    internal static async Task<int> ReportAsync(Exception error, IServiceProvider services, TextWriter? output)
    {
        var safe = IsSafe(error);
        var message = safe ? error.Message : Describe(error, services);
        if (output is not null)
            await output.WriteLineAsync(message.AsMemory(), CancellationToken.None).ConfigureAwait(false);
        var cause = safe ? error.InnerException : error;
        if (cause is not null && error is not CommandFailedException)
        {
            // The command has already shown its failure. A custom reporter cannot change its exit code or keep it running.
            await ExceptionReporting.ReportSafelyAsync(services, null,
                services.GetService<ILogger<ExceptionHandler>>() ?? NullLogger<ExceptionHandler>.Instance, "command", cause, CancellationToken.None).ConfigureAwait(false);
        }
        if (output is null)
            throw new CommandFailedException(message, error);
        return CommandExitCodes.Failure;
    }

    private static string Describe(Exception error, IServiceProvider services)
    {
        foreach (var describer in services.GetServices<IFailureDescriber>())
            if (describer.Describe(error) is { } message)
                return ConsoleText.SingleLine(message);
        return RuntimeCommands.Message("failed");
    }

    internal static bool IsSafe(Exception error) => error is CommandFailedException || error.Data["larasharp.config.safe"] is true;

    private static string StartupDetails(Exception error)
    {
        var text = new StringBuilder(RuntimeCommands.Message("failed"));
        if (ProviderRegistry.FindFailedProvider(error) is { } provider)
            text.AppendLine().Append("The provider ").Append(provider).Append(" failed in Register.");
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            text.AppendLine().Append(current.GetType().FullName);
            if (new StackTrace(current, true) is { FrameCount: > 0 } stack)
                text.AppendLine().Append(stack.ToString().TrimEnd());
        }
        return text.ToString();
    }
}
