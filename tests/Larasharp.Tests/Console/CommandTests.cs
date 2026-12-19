using System.Globalization;
using Larasharp.Host;
using Xunit;

namespace Larasharp.Tests;

public sealed class CommandTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("cli tests ");
    private readonly StringWriter output = new(CultureInfo.InvariantCulture);
    private readonly StringWriter error = new(CultureInfo.InvariantCulture);

    public void Dispose()
    {
        output.Dispose();
        error.Dispose();
        root.Delete(true);
    }

    [Fact]
    public async Task RegistersAndParsesCommands()
    {
        var line = CommandLine.Create(root.FullName);
        line.Register("inspect {key} {path?} {--dry} {--limit=10} {--tag=*}", "Inspect", (args, writer) =>
        {
            Assert.Equal("alpha", args.Get("key"));
            Assert.Equal("-path", args.Get("path"));
            Assert.True(args.Has("dry"));
            Assert.Equal("10", args.Get("limit"));
            Assert.Equal(["one", "two"], args.All("tag"));
            return writer.WriteLineAsync(args.Get("key"));
        });
        Assert.Equal(0, await line.RunAsync(["inspect", "--dry", "alpha", "--tag=one", "--tag", "two", "--", "-path"], output, error));
        Assert.Equal("alpha", output.ToString().Trim());
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData("list", "make:listener")]
    [InlineData("help make:module", "make:module {module}")]
    [InlineData("make:endpoint --help", "{module} {name}")]
    [InlineData("-h", "make:event")]
    public async Task ShowsRegisteredCommands(string input, string expected)
    {
        ArgumentNullException.ThrowIfNull(input);
        Assert.Equal(0, await CommandLine.Create(root.FullName).RunAsync(input.Split(' '), output, error));
        Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
        Assert.Empty(root.GetFileSystemInfos());
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("help missing")]
    [InlineData("make:endpoint Demo")]
    [InlineData("make:module ../Demo")]
    [InlineData("make:module Con")]
    [InlineData("make:module Demo Extra")]
    [InlineData("make:module Demo --force")]
    [InlineData("inspect --verbose=no")]
    [InlineData("inspect --limit")]
    [InlineData("inspect --limit=1 --limit=2")]
    public async Task RejectsInvalidInput(string input)
    {
        var line = CommandLine.Create(root.FullName);
        line.Register("inspect {--limit=} {--verbose}", "Inspect", (_, _) => Task.CompletedTask);
        ArgumentNullException.ThrowIfNull(input);
        Assert.Equal(1, await line.RunAsync(input.Split(' '), output, error));
        Assert.Empty(output.ToString());
        Assert.NotEmpty(error.ToString());
        Assert.Empty(root.GetFileSystemInfos());
    }

    [Fact(DisplayName = "LS-008__generators")]
    public async Task GeneratesSourcesAndFiveFailingTests()
    {
        var line = CommandLine.Create(root.FullName);
        Assert.Equal(0, await line.RunAsync(["make:module", "Demo"], output, error));
        Assert.Equal(0, await line.RunAsync(["make:event", "Demo", "Changed"], output, error));
        Assert.Equal(0, await line.RunAsync(["make:listener", "Demo", "Observe", "Changed"], output, error));
        Assert.Equal(0, await line.RunAsync(["make:endpoint", "Demo", "ReadItem"], output, error));
        var files = root.GetFiles("*.cs", SearchOption.AllDirectories);
        Assert.Equal(7, files.Length);
        var tests = files.Single(file => file.Name == "ReadItemTests.cs");
        var lines = await File.ReadAllLinesAsync(tests.FullName, TestContext.Current.CancellationToken);
        Assert.Equal(5, lines.Count(line => line.Contains("Assert.Fail", StringComparison.Ordinal)));
        Assert.Empty(error.ToString());
    }

    [Fact]
    public async Task RejectsCollisionsBeforeWritingAnyFile()
    {
        var folder = root.CreateSubdirectory(Path.Combine("tests", "Larasharp.Tests", "Demo"));
        var path = Path.Combine(folder.FullName, "ReadItemTests.cs");
        await File.WriteAllTextAsync(path, "existing", TestContext.Current.CancellationToken);
        Assert.Equal(1, await CommandLine.Create(root.FullName).RunAsync(["make:endpoint", "Demo", "ReadItem"], output, error));
        Assert.Single(root.GetFiles("*", SearchOption.AllDirectories));
        Assert.Equal("existing", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }
}
