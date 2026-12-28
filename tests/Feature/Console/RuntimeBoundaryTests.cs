using Larasharp.Framework.Bootstrap;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Console;
using Npgsql;
using StackExchange.Redis;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Feature.Console;

public sealed class RuntimeBoundaryTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("console boundary ");
    private readonly ConsoleKernel kernel;

    public RuntimeBoundaryTests()
    {
        var project = ProjectRoot.Find(AppContext.BaseDirectory);
        File.Copy(Path.Combine(project, ".env.example"), Path.Combine(root.FullName, ".env.example"));
        EnvironmentFile.Initialize(root.FullName);
        kernel = Application.Configure().CreateConsole(root.FullName);
    }

    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData("queue:work null --queue=fast,slow --stop-when-empty", 0)]
    [InlineData("queue:work null --queue=fast --once", 0)]
    [InlineData("queue:work null --backoff=1,5,10 --stop-when-empty", 0)]
    [InlineData("queue:work null --backoff=1,-5 --stop-when-empty", 1)]
    [InlineData("queue:work null --backoff=1,,5 --stop-when-empty", 1)]
    [InlineData("queue:work null --backoff= --stop-when-empty", 1)]
    [InlineData("queue:work --timeout=0 --once", 1)]
    [InlineData("queue:work --max-jobs=bad --stop-when-empty", 1)]
    [InlineData("queue:work --once --max-jobs=notanumber", 1)]
    [InlineData("queue:retry bad-id", 1)]
    [InlineData("queue:retry all", 1)]
    [InlineData("queue:forget bad-id", 1)]
    [InlineData("queue:forget 00000000-0000-0000-0000-000000000001", 1)]
    [InlineData("queue:flush", 0)]
    [InlineData("queue:prune-failed --hours=0", 0)]
    [InlineData("queue:prune-failed --hours=-1", 1)]
    [InlineData("queue:restart", 0)]
    public async Task QueueCommandsReportWorkerAndFailedJobOutcomes(string input, int expected)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        ArgumentNullException.ThrowIfNull(input);
        Assert.Equal(expected, await kernel.RunAsync(input.Split(' '), output, error));
        Assert.Equal(expected == 0 ? "" : RuntimeCommands.Message("failed"), error.ToString().Trim());
        if (expected != 0)
            Assert.Empty(output.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServeRejectsMissingConfigurationBeforeBinding(bool explicitUrl)
    {
        File.Delete(Path.Combine(root.FullName, ".env"));
        string[] input = explicitUrl ? ["serve", "--urls=http://127.0.0.1:0"] : ["serve"];
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(1, await kernel.RunAsync(input, TextWriter.Null, error));
        Assert.NotEmpty(error.ToString());
    }

    [Fact]
    public async Task ServeRejectsInvalidUrls()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(1, await kernel.RunAsync(["serve", "--urls=not-a-uri"], output, error));
        Assert.Empty(output.ToString());
        Assert.NotEmpty(error.ToString());
    }

    [Fact]
    public async Task RuntimeFailuresReturnOneWithoutLeakingDetails()
    {
        Exception[] failures =
        [
            new NotSupportedException("private"),
            new HttpRequestException("private"),
            new UnauthorizedAccessException("private"),
            new NpgsqlException("private"),
            new RedisException("private"),
            new TimeoutException("private"),
            new TaskCanceledException("private"),
            new InvalidDataException("PRIVATE_SECRET"),
            new OverflowException("private"),
        ];
        foreach (var failure in failures)
        {
            using var writer = new FailingWriter(failure);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(1, await kernel.RunAsync(["about"], writer, error));
            var text = error.ToString();
            Assert.StartsWith(RuntimeCommands.Message("failed"), text, StringComparison.Ordinal);
            Assert.Contains(failure.GetType().FullName!, text, StringComparison.Ordinal);
            Assert.Contains("FailingWriter.WriteLineAsync", text, StringComparison.Ordinal);
            Assert.DoesNotContain(failure.Message, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(typeof(OperationCanceledException))]
    [InlineData(typeof(OutOfMemoryException))]
    public async Task CancellationAndMemoryExhaustionPropagate(Type type)
    {
        var failure = (Exception)Activator.CreateInstance(type)!;
        using var cancellation = new CancellationTokenSource();
        using var writer = new FailingWriter(failure, cancellation);
        var actual = await Record.ExceptionAsync(() => kernel.RunAsync(["about"], writer, TextWriter.Null, null, cancellation.Token));
        Assert.Same(failure, actual);
    }

    private sealed class FailingWriter(Exception failure, CancellationTokenSource? cancellation = null) : StringWriter(CultureInfo.InvariantCulture)
    {
        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            if (cancellation is not null)
                await cancellation.CancelAsync().ConfigureAwait(false);
            throw failure;
        }
    }
}
