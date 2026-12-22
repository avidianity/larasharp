using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Filesystem;

internal static class FilesystemTelemetry
{
    public static async Task<T> RunAsync<T>(string operation, string driver, Func<Task<T>> action)
    {
        using var activity = TraceSource.StartActivity($"filesystem.{operation}", ActivityKind.Client);
        activity?.SetTag("filesystem.operation", operation);
        activity?.SetTag("filesystem.driver", driver);
        var tags = new TagList { { "filesystem.operation", operation }, { "filesystem.driver", driver } };
        Operations.Add(1, tags);
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Errors.Add(1, tags);
            activity?.SetStatus(ActivityStatusCode.Error, error.Message);
            activity?.SetTag("error.type", error.GetType().FullName);
            throw;
        }
    }

    private static readonly ActivitySource TraceSource = new("Larasharp.Filesystem");
    private static readonly Meter Metrics = new("Larasharp.Filesystem");
    private static readonly Counter<long> Operations = Metrics.CreateCounter<long>("filesystem.operations", "{operation}");
    private static readonly Counter<long> Errors = Metrics.CreateCounter<long>("filesystem.errors", "{error}");
}
