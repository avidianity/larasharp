using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control;

public sealed class CellControlTests
{
    [Fact]
    public async Task TheListNeedsNoSettings()
    {
        Assert.Equal(CommandExitCodes.Success, await CellControl.RunAsync(["list"], TestContext.Current.CancellationToken).ConfigureAwait(true));
        var (code, output, _) = await RunAsync("list").ConfigureAwait(true);

        Assert.Equal(CommandExitCodes.Success, code);
        Assert.Contains("control:work", output, StringComparison.Ordinal);
        Assert.Contains("operation:retry", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AnActionRefusesAnInputThatIgnoresUnknownFields()
    {
        var error = Assert.Throws<ArgumentException>(() => new LooseAction());

        Assert.Contains("UnmappedMemberHandling", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitingEndsWithTheConditionOrTheLimit()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.True(await Waiting.UntilAsync(_ => Task.FromResult(true), TimeSpan.Zero, TimeProvider.System, token).ConfigureAwait(true));
        Assert.False(await Waiting.UntilAsync(_ => Task.FromResult(false), TimeSpan.Zero, TimeProvider.System, token).ConfigureAwait(true));
        var asked = 0;
        Assert.True(await Waiting.UntilAsync(_ => Task.FromResult(++asked == 2), TimeSpan.FromMinutes(1), TimeProvider.System, token).ConfigureAwait(true));
    }

    private static async Task<(int Code, string Output, string Error)> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CellControl.RunAsync(args, Path.GetTempPath(), [new OperationsPart()], output, error, TestContext.Current.CancellationToken).ConfigureAwait(false);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class LooseAction() : OperationAction<object>("cell.drain", JsonSerializerOptions.Web.GetTypeInfo<object>())
    {
        protected override Task RunAsync(object input, OperationRun run, CancellationToken cancellationToken) => Task.CompletedTask;

        protected override Task CancelAsync(object input, OperationRun run, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
