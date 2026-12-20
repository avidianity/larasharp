using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class JobCommandsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RetryReportsInvalidGuidWithoutThrowing()
    {
        var (exit, output, error) = await RunAsync((queue, stdout, stderr) =>
            JobCommands.RetryAsync(queue, ["not-a-guid"], stdout, stderr, Token));
        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.Contains("not-a-guid", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetryAllReportsEmptyFailedJobsClearly()
    {
        var (exit, output, error) = await RunAsync((queue, stdout, stderr) =>
            JobCommands.RetryAsync(queue, ["all"], stdout, stderr, Token));
        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.Equal("No retryable failed jobs found.", error.Trim());
    }

    [Fact]
    public async Task ForgetReportsInvalidGuidWithoutThrowing()
    {
        var (exit, output, error) = await RunAsync((queue, stdout, stderr) =>
            JobCommands.ForgetAsync(queue, "not-a-guid", stdout, stderr, Token));
        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.Contains("not-a-guid", error, StringComparison.Ordinal);
    }

    private static async Task<(int Exit, string Output, string Error)> RunAsync(
        Func<QueueManager, StringWriter, StringWriter, Task<int>> command)
    {
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("null", new NullQueueDriver())],
            Default = "null",
            Registry = new JobRegistry(),
            Atomics = new MemoryAtomicStore(new Clock()),
        });
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await command(queue, output, error).ConfigureAwait(false);
        return (exit, output.ToString(), error.ToString());
    }
}
