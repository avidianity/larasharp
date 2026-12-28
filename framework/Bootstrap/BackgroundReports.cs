using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Bootstrap;

/// <summary>The host rethrows failures during shutdown in StopHost mode. In Ignore mode it only logs them.</summary>
internal sealed class BackgroundReports
{
    private readonly List<(Task Work, Task Report)> pending = [];

    internal BackgroundReports(IServiceProvider services, TextWriter? output)
    {
        if (output is null || services.GetRequiredService<IOptions<HostOptions>>().Value.BackgroundServiceExceptionBehavior != BackgroundServiceExceptionBehavior.Ignore)
            return;
        foreach (var service in services.GetServices<IHostedService>().OfType<BackgroundService>())
            if (service.ExecuteTask is { } task)
                pending.Add((task, ObserveAsync(task, services, output)));
    }

    internal Task FinishAsync() => Task.WhenAll(pending.Where(pair => pair.Work.IsCompleted).Select(pair => pair.Report));

    private static async Task ObserveAsync(Task task, IServiceProvider services, TextWriter output)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception error) when (task.IsFaulted && error is not OutOfMemoryException)
        {
            await CommandFailure.ReportAsync(error, services, output).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (task.IsCanceled)
        {
            // Normal shutdown.
        }
    }
}
