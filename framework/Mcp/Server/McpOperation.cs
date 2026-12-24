using ModelContextProtocol;
using System.Diagnostics;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Traces, measures, and logs one protocol request. Arguments and resource URIs are never recorded.</summary>
internal static partial class McpOperation
{
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Refused = "refused";
    public const string Canceled = "canceled";

    /// <summary>Runs one request. The primitive is read again at the end, because the action can choose it.</summary>
    public static async Task<T> RunAsync<T>(
        McpInvocation call, string method, Func<string?> primitive, Func<Task<T>> action, CancellationToken cancellationToken, Func<T, bool>? failed = null)
    {
        var started = Stopwatch.GetTimestamp();
        using var activity = McpTelemetry.Start(call.Server.Name, method);
        var outcome = Failed;
        try
        {
            var result = await action().ConfigureAwait(false);
            outcome = failed?.Invoke(result) == true ? Failed : Succeeded;
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = Canceled;
            throw;
        }
        catch (McpProtocolException error) when (error.ErrorCode != McpErrorCode.InternalError)
        {
            outcome = Refused;
            throw;
        }
        catch (Exception error) when (error is not McpException)
        {
            var failure = await McpFailure.FromAsync(error, call, primitive(), cancellationToken).ConfigureAwait(false);
            outcome = failure.IsServerError ? Failed : Refused;
            throw failure.ToProtocol();
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(started);
            McpTelemetry.Record(activity, call.Server.Name, method, primitive(), outcome, elapsed);
            Log(call, method, primitive() ?? "-", outcome, elapsed.TotalMilliseconds);
        }
    }

    private static void Log(McpInvocation call, string method, string primitive, string outcome, double milliseconds)
    {
        if (call.Services.GetService<ILoggerFactory>()?.CreateLogger(McpTelemetry.SourceName) is { } logger)
            Completed(logger, method, primitive, call.Server.Name, outcome, milliseconds);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "MCP {Method} {Primitive} on server {Server} {Outcome} in {ElapsedMilliseconds} ms.")]
    private static partial void Completed(
        ILogger logger, string method, string primitive, string server, string outcome, double elapsedMilliseconds);
}
