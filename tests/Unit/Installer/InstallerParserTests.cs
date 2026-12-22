using Larasharp.Installer;
using Xunit;

namespace Larasharp.Tests.Unit.Installer;

public sealed class InstallerParserTests
{
    [Theory]
    [InlineData("")]
    [InlineData("-h")]
    [InlineData("--help")]
    [InlineData("help")]
    [InlineData("help new")]
    [InlineData("new -h")]
    [InlineData("new --help")]
    [InlineData("new demo --help")]
    public void ParsesHelpCommands(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var args = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = InstallerParser.Parse(args);
        Assert.Equal(InstallerParser.CommandKind.Help, result.Kind);
    }

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void ParsesVersionCommands(string flag)
    {
        var result = InstallerParser.Parse([flag]);
        Assert.Equal(InstallerParser.CommandKind.Version, result.Kind);
    }

    [Fact]
    public void ParsesEndOfOptionsAndCaseInsensitiveChoices()
    {
        var result = InstallerParser.Parse([
            "new", "--no-install", "--database=POSTGRES", "--cache", "DATABASE",
            "--queue=Sync", "--mail", "SendGrid", "--branch", "release/v1",
            "--framework-version", "1.2.3-rc.1+meta", "--source", "https://example.test/v3/index.json",
            "--", "my-app",
        ]);

        Assert.Equal(InstallerParser.CommandKind.New, result.Kind);
        Assert.Equal("my-app", result.Options.Target);
        Assert.Equal("postgres", result.Options.Database);
        Assert.Equal("database", result.Options.Cache);
        Assert.Equal("sync", result.Options.Queue);
        Assert.Equal("sendgrid", result.Options.Mail);
        Assert.Equal("release/v1", result.Options.Branch);
        Assert.Equal("1.2.3-rc.1+meta", result.Options.FrameworkVersion);
        Assert.Equal("https://example.test/v3/index.json", result.Options.Source);
        Assert.True(result.Options.NoInstall);
    }

    [Theory]
    [InlineData(new[] { "-h", "extra" }, "Unexpected argument")]
    [InlineData(new[] { "--help", "extra" }, "Unexpected argument")]
    [InlineData(new[] { "-V", "extra" }, "Unexpected argument")]
    [InlineData(new[] { "--version", "extra" }, "Unexpected argument")]
    [InlineData(new[] { "help", "unknown" }, "Unknown command")]
    [InlineData(new[] { "help", "new", "extra" }, "Unexpected argument")]
    [InlineData(new[] { "unknown" }, "Unknown command")]
    [InlineData(new[] { "new", "" }, "must not be empty")]
    [InlineData(new[] { "new", "   " }, "must not be empty")]
    [InlineData(new[] { "new", "", "demo" }, "must not be empty")]
    [InlineData(new[] { "new", "one", "two" }, "Unexpected argument")]
    [InlineData(new[] { "new", "--", "one", "two" }, "Unexpected argument")]
    [InlineData(new[] { "new", "demo", "--unknown" }, "Unknown option")]
    [InlineData(new[] { "new", "demo", "--force=true" }, "Unknown option")]
    [InlineData(new[] { "new", "demo", "--git=false" }, "Unknown option")]
    [InlineData(new[] { "new", "demo", "--force", "--force" }, "Duplicate option")]
    [InlineData(new[] { "new", "demo", "-f", "--force" }, "Duplicate option")]
    [InlineData(new[] { "new", "demo", "-n", "--no-interaction" }, "Duplicate option")]
    [InlineData(new[] { "new", "demo", "--db=postgres", "--database=none" }, "Duplicate option")]
    [InlineData(new[] { "new", "demo", "--cache=array", "--cache=redis" }, "Duplicate option")]
    [InlineData(new[] { "new", "demo", "--source=/a", "--source=/b" }, "Duplicate option")]
    [InlineData(new[] { "new", "demo", "--database" }, "requires a value")]
    [InlineData(new[] { "new", "demo", "--source", "--no-install" }, "requires a value")]
    [InlineData(new[] { "new", "demo", "--branch", "--git" }, "requires a value")]
    [InlineData(new[] { "new", "demo", "--database=" }, "must not be empty")]
    [InlineData(new[] { "new", "demo", "--cache=" }, "must not be empty")]
    [InlineData(new[] { "new", "demo", "--queue=" }, "must not be empty")]
    [InlineData(new[] { "new", "demo", "--mail=" }, "must not be empty")]
    [InlineData(new[] { "new", "demo", "--branch=" }, "must not be empty")]
    [InlineData(new[] { "new", "demo", "--framework-version=" }, "must not be empty")]
    [InlineData(new[] { "new", "demo", "--source=" }, "must not be empty")]
    [InlineData(new[] { "new", "demo", "--database=mysql" }, "Invalid value")]
    [InlineData(new[] { "new", "demo", "--db=none", "--cache=database" }, "Cache store 'database' cannot be used")]
    [InlineData(new[] { "new", "demo", "--db=none", "--queue=database" }, "Queue connection 'database' cannot be used")]
    public void RejectsMalformedOrConflictingArguments(string[] args, string expectedError)
    {
        var exception = Assert.Throws<InvalidDataException>(() => InstallerParser.Parse(args));
        Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InteractiveModeFiltersDatabaseChoicesWhenDatabaseIsNone()
    {
        using var input = new StringReader("none\nredis\nredis\nlog\nno\n");
        using var output = new StringWriter();
        var options = await InstallerParser.PromptMissingAsync(
            new InstallerOptions { Target = "no-db-app" },
            input,
            output,
            interactive: true);

        Assert.Equal("none", options.Database);
        Assert.Equal("redis", options.Cache);
        Assert.Equal("redis", options.Queue);
        Assert.Contains("[array/redis]", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("[sync/redis]", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InteractiveModeReportsOptionNameOnInvalidChoice()
    {
        using var input = new StringReader("mysql\n");
        using var output = new StringWriter();
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => InstallerParser.PromptMissingAsync(
            new InstallerOptions { Target = "demo" },
            input,
            output,
            interactive: true));

        Assert.Contains("--database", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonInteractiveModeRejectsIncompatiblePrebuiltOptions()
    {
        var options = new InstallerOptions { Target = "demo", Database = "none", Queue = "database" };
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            InstallerParser.PromptMissingAsync(options, TextReader.Null, TextWriter.Null, interactive: false));

        Assert.Contains("Queue connection 'database'", exception.Message, StringComparison.Ordinal);
    }
}
