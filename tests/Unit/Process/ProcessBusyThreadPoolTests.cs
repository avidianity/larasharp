using System.Diagnostics.CodeAnalysis;
using Larasharp.Framework.Process;
using Xunit;

namespace Larasharp.Tests.Unit.Process;

[Collection(BusyThreadPoolGroup.Name)]
public sealed class ProcessBusyThreadPoolTests
{
    [Fact]
    public async Task KeepsAllOutputWhenTheThreadPoolIsBusy()
    {
        var token = TestContext.Current.CancellationToken;
        var factory = new ProcessFactory(new SystemProcessRunner());
        using var stop = new CancellationTokenSource();
        var blockers = Enumerable.Range(0, 200).Select(_ => Task.Run(() => OccupyThreadPoolAsync(stop.Token), token)).ToArray();

        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(async index =>
        {
            await Task.Delay(index * 20, token).ConfigureAwait(false);
            return await factory.RunAsync("echo hello", cancellationToken: token).ConfigureAwait(false);
        }));

        await stop.CancelAsync();
        await Task.WhenAll(blockers);
        Assert.All(results, static result => Assert.Equal("hello", result.Output.Trim()));
    }

    [SuppressMessage("Performance", "CA1849:Call async methods when in an async method", Justification = "The test must block thread pool threads.")]
    private static async Task OccupyThreadPoolAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            Thread.Sleep(100);
            await Task.Yield();
        }
    }
}
