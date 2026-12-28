using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Logging;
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
            throw await ReportAsync(error, null).ConfigureAwait(false);
        }
    }

    internal static async Task<Exception> ReportAsync(Exception error, IServiceProvider? services)
    {
        if (IsSafe(error))
            return error is CommandFailedException or InvalidDataException ? error : SettingsError.From(error);
        if (services is null)
            return new InvalidDataException(StartupDetails(error), error);

        try
        {
            var scope = services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var log = scope.ServiceProvider.GetRequiredService<Log>();
                await log.WriteAsync(Severity.Error, "console.failed", error,
                    [new("exception", error.ToString())], CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            return new CommandFailedException(StartupDetails(error), error);
        }
        foreach (var describer in services.GetServices<IFailureDescriber>())
            if (describer.Describe(error) is { } message)
                return new CommandFailedException(message, error);
        return new InvalidDataException(RuntimeCommands.Message("failed"), error) { Data = { ["larasharp.config.safe"] = true } };
    }

    private static bool IsSafe(Exception error) => error is CommandFailedException || error.Data["larasharp.config.safe"] is true;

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
