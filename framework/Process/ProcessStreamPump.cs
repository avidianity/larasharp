using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Process;

internal static class ProcessStreamPump
{
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Child processes may exit before consuming all standard input.")]
    public static async Task WriteStandardInputAsync(StreamWriter standardInput, string? input)
    {
        try
        {
            if (input is not null)
            {
                await standardInput.WriteAsync(input).ConfigureAwait(false);
                await standardInput.FlushAsync().ConfigureAwait(false);
            }

            standardInput.Close();
        }
        catch (Exception)
        {
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Stream closure during forced termination must not crash output readers.")]
    public static async Task PumpAsync(StreamReader reader, ProcessOutputType type, ProcessOutputBuffer outputBuffer)
    {
        var buffer = new char[4096];
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
                if (read <= 0)
                    break;

                outputBuffer.Append(type, new string(buffer, 0, read));
            }
        }
        catch (Exception)
        {
        }
    }

    public static async Task WatchIdleTimeoutAsync(
        ProcessOutputBuffer outputBuffer,
        TimeSpan idleLimit,
        CancellationToken token)
    {
        var pollMs = Math.Clamp(idleLimit.TotalMilliseconds / 4, 15, 250);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(pollMs));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (outputBuffer.TimeSinceLastActivity() >= idleLimit)
                    return;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public static async Task DelaySilentlyAsync(TimeSpan delay, CancellationToken token)
    {
        try
        {
            await Task.Delay(delay, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
