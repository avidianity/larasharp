using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Console;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Feature.Console;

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
        var line = CommandRegistry.Create(root.FullName);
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
    [InlineData("make:controller --help", "{module} {name}")]
    [InlineData("-h", "make:event")]
    [InlineData("--help --help", "help {command?}")]
    [InlineData("-h --help", "help {command?}")]
    public async Task ShowsRegisteredCommands(string input, string expected)
    {
        ArgumentNullException.ThrowIfNull(input);
        Assert.Equal(0, await CommandRegistry.Create(root.FullName).RunAsync(input.Split(' '), output, error));
        Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
        Assert.Empty(root.GetFileSystemInfos());
    }

    [Theory]
    [InlineData("queue:work", "{--stop-when-empty} {--once}")]
    [InlineData("queue:prune-failed", "{--hours=24}")]
    [InlineData("queue:retry", "{id}")]
    [InlineData("make:migration", "{name}")]
    public async Task ShowsRuntimeSignaturesWithoutLoadingConfiguration(string command, string parameter)
    {
        var line = CommandRegistry.Create(root.FullName);
        RuntimeCommands.Register(line, Application.Configure(), root.FullName);
        Assert.Equal(0, await line.RunAsync(["help", command], output, error));
        Assert.Contains(parameter, output.ToString(), StringComparison.Ordinal);
        Assert.Empty(root.GetFileSystemInfos());
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("help missing")]
    [InlineData("make:controller Demo")]
    [InlineData("make:module ../Demo")]
    [InlineData("make:provider ../Demo")]
    [InlineData("make:command AUX")]
    [InlineData("make:job Demo ../../Outside")]
    [InlineData("make:module Con")]
    [InlineData("make:module Demo Extra")]
    [InlineData("make:module Demo --force")]
    [InlineData("inspect --verbose=no")]
    [InlineData("inspect --limit")]
    public async Task RejectsInvalidInput(string input)
    {
        var line = CommandRegistry.Create(root.FullName);
        line.Register("inspect {--limit=} {--verbose}", "Inspect", (_, _) => Task.CompletedTask);
        ArgumentNullException.ThrowIfNull(input);
        Assert.Equal(1, await line.RunAsync(input.Split(' '), output, error));
        Assert.Empty(output.ToString());
        Assert.NotEmpty(error.ToString());
        Assert.Empty(root.GetFileSystemInfos());
    }

    [Fact]
    public void FindsProjectRootFromNestedDirectory()
    {
        var app = root.CreateSubdirectory("app");
        using var project = File.Create(Path.Combine(app.FullName, "Larasharp.App.csproj"));
        var module = app.CreateSubdirectory("Modules/Demo");
        Assert.Equal(root.FullName, ProjectRoot.Find(module.FullName));
    }

    [Fact(DisplayName = "LS-008__generators")]
    public async Task GeneratesSourcesAndControllerTests()
    {
        var line = CommandRegistry.Create(root.FullName);
        Assert.Equal(0, await line.RunAsync(["make:module", "Demo"], output, error));
        Assert.Equal(0, await line.RunAsync(["make:event", "Demo", "Changed"], output, error));
        Assert.Equal(0, await line.RunAsync(["make:listener", "Demo", "Observe", "Changed"], output, error));
        Assert.Equal(0, await line.RunAsync(["make:controller", "Demo", "ReadItem"], output, error));
        Assert.Equal(0, await line.RunAsync(["make:provider", "Payments"], output, error));
        Assert.Equal(0, await line.RunAsync(["make:command", "ReadTotals"], output, error));
        Assert.Equal(0, await line.RunAsync(["make:job", "Demo", "SyncTotals"], output, error));
        var files = root.GetFiles("*.cs", SearchOption.AllDirectories);
        string[] expected =
        [
            "app/Console/Commands/ReadTotalsCommand.cs",
            "app/Modules/Demo/Actions/ReadItemAction.cs",
            "app/Modules/Demo/DemoModule.cs",
            "app/Modules/Demo/Events/Changed.cs",
            "app/Modules/Demo/Http/Controllers/ReadItemController.cs",
            "app/Modules/Demo/Http/Requests/ReadItemRequest.cs",
            "app/Modules/Demo/Http/Validators/ReadItemValidator.cs",
            "app/Modules/Demo/Jobs/SyncTotalsJob.cs",
            "app/Modules/Demo/Listeners/Observe.cs",
            "app/Providers/PaymentsServiceProvider.cs",
            "tests/Feature/Modules/Demo/ReadItemTests.cs",
        ];
        Assert.Equal(expected, files.Select(file => Path.GetRelativePath(root.FullName, file.FullName)
            .Replace(Path.DirectorySeparatorChar, '/')).Order(StringComparer.Ordinal));
        foreach (var file in files)
        {
            var folder = Path.GetRelativePath(root.FullName, file.DirectoryName!).Replace(Path.DirectorySeparatorChar, '.');
            var project = folder.StartsWith("app.", StringComparison.Ordinal) ? "Larasharp.App" : "Larasharp.Tests";
            var expectedNamespace = project + folder[folder.IndexOf('.', StringComparison.Ordinal)..];
            var content = await File.ReadAllTextAsync(file.FullName, TestContext.Current.CancellationToken);
            Assert.DoesNotContain("{{", content, StringComparison.Ordinal);
            Assert.Contains($"namespace {expectedNamespace};", content, StringComparison.Ordinal);
        }
        var tests = files.Single(file => file.Name == "ReadItemTests.cs");
        var source = await File.ReadAllTextAsync(tests.FullName, TestContext.Current.CancellationToken);
        Assert.Contains("StartTestClientAsync", source, StringComparison.Ordinal);
        Assert.Contains("AssertUnprocessable", source, StringComparison.Ordinal);
        Assert.Contains("HttpStatusCode.NotImplemented", source, StringComparison.Ordinal);
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData("make:controller OrderHistory ReadItem", "ReadItemController.cs", "order-history/read-item")]
    [InlineData("make:command ReadTotals", "ReadTotalsCommand.cs", "app:read-totals")]
    [InlineData("make:listener Demo Observe Changed", "Observe.cs", "IListener<Changed>")]
    [InlineData("make:listener Billing OrderPlaced OrderPlaced", "OrderPlaced.cs", "IListener<Events.OrderPlaced>")]
    [InlineData("make:listener Billing OrderPlaced OrderPlaced", "OrderPlaced.cs", "HandleAsync(Events.OrderPlaced message, CancellationToken cancellationToken)")]
    [InlineData("make:listener Billing Events Events", "Events.cs", "IListener<Larasharp.App.Modules.Billing.Events.Events>")]
    [InlineData("make:listener Billing Events Events", "Events.cs", "HandleAsync(Larasharp.App.Modules.Billing.Events.Events message, CancellationToken cancellationToken)")]
    [InlineData("make:listener Billing Events OrderPlaced", "Events.cs", "IListener<Larasharp.App.Modules.Billing.Events.OrderPlaced>")]
    public async Task ExpandsNamesInGeneratedSources(string input, string fileName, string expected)
    {
        ArgumentNullException.ThrowIfNull(input);
        Assert.Equal(0, await CommandRegistry.Create(root.FullName).RunAsync(input.Split(' '), output, error));
        var file = Assert.Single(root.GetFiles(fileName, SearchOption.AllDirectories));
        var content = await File.ReadAllTextAsync(file.FullName, TestContext.Current.CancellationToken);
        Assert.Contains(expected, content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GeneratorsCreateTheModuleProviderOnce()
    {
        var line = CommandRegistry.Create(root.FullName);
        Assert.Equal(0, await line.RunAsync(["make:job", "Demo", "First"], output, error));
        var provider = Assert.Single(root.GetFiles("DemoModule.cs", SearchOption.AllDirectories));
        await File.AppendAllTextAsync(provider.FullName, "// retained", TestContext.Current.CancellationToken);
        Assert.Equal(0, await line.RunAsync(["make:controller", "Demo", "Second"], output, error));
        Assert.EndsWith("// retained", await File.ReadAllTextAsync(provider.FullName, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsCollisionsBeforeWritingAnyFile()
    {
        var folder = root.CreateSubdirectory(Path.Combine("tests", "Feature", "Modules", "Demo"));
        var path = Path.Combine(folder.FullName, "ReadItemTests.cs");
        await File.WriteAllTextAsync(path, "existing", TestContext.Current.CancellationToken);
        Assert.Equal(1, await CommandRegistry.Create(root.FullName).RunAsync(["make:controller", "Demo", "ReadItem"], output, error));
        Assert.Single(root.GetFiles("*", SearchOption.AllDirectories));
        Assert.Equal("existing", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("{users*}", 1)]
    [InlineData("{users?*}", 0)]
    public async Task PositionalArraysRespectOptionsAndLiteralSeparator(string signature, int emptyExit)
    {
        var line = CommandRegistry.Create(root.FullName);
        line.Register("send {team} " + signature + " {--dry}", "Send", (args, writer) =>
            writer.WriteAsync(string.Join(',', args.All("users"))));
        Assert.Equal(emptyExit, await line.RunAsync(["send", "team"], output, error));
        Assert.Equal(0, await line.RunAsync(["send", "team", "one", "--dry", "two", "--", "-three"], output, error));
        Assert.Equal("one,two,-three", output.ToString());
    }

    [Theory]
    [InlineData("{users*} {extra}")]
    [InlineData("{users?*} {extra?}")]
    [InlineData("{users*=default}")]
    [InlineData("{--users*}")]
    public void RejectsAmbiguousArrays(string signature)
    {
        var line = CommandRegistry.Create(root.FullName);
        Assert.Throws<ArgumentException>(() => line.Register("send " + signature, "Send", (_, _) => Task.CompletedTask));
    }

    [Theory]
    [InlineData("{team?} {user}")]
    [InlineData("{team?} {--dry} {users*}")]
    [InlineData("{team=all} {user}")]
    public void RequiredPositionalsCannotFollowOptionalOnes(string signature)
    {
        var line = CommandRegistry.Create(root.FullName);
        Assert.Throws<ArgumentException>(() => line.Register("send " + signature, "Send", (_, _) => Task.CompletedTask));
    }

    [Theory]
    [InlineData("inspect {name} {--name}")]
    [InlineData("inspect missing-braces")]
    [InlineData("inspect {}")]
    [InlineData("inspect {bad!name}")]
    [InlineData("inspect {--opt?}")]
    [InlineData("inspect {arg?=1}")]
    public void RejectsMalformedOrDuplicateSignatureParameters(string signature)
    {
        var line = CommandRegistry.Create(root.FullName);
        Assert.Throws<ArgumentException>(() => line.Register(signature, "Inspect", (_, _) => Task.CompletedTask));
    }

    [Fact]
    public void RejectsDuplicateCommandRegistration()
    {
        var line = CommandRegistry.Create(root.FullName);
        line.Register("custom:run", "First", (_, _) => Task.CompletedTask);
        Assert.Throws<ArgumentException>(() => line.Register("custom:run", "Second", (_, _) => Task.CompletedTask));
    }

    [Fact]
    public async Task DistinguishesSingleDashPositionalFromUnknownShortOptionAndOptionAfterValueFlag()
    {
        var line = CommandRegistry.Create(root.FullName);
        line.Register("inspect {target?} {--limit=} {--verbose}", "Inspect", (args, writer) =>
            writer.WriteAsync(args.Get("target") ?? ""));

        Assert.Equal(0, await line.RunAsync(["inspect", "-"], output, error));
        Assert.Equal("-", output.ToString());
        Assert.Empty(error.ToString());

        Assert.Equal(1, await line.RunAsync(["inspect", "-x"], output, error));
        Assert.NotEmpty(error.ToString());

        error.GetStringBuilder().Clear();
        Assert.Equal(1, await line.RunAsync(["inspect", "--limit", "--verbose"], output, error));
        Assert.NotEmpty(error.ToString());
    }

    [Fact]
    public async Task HelpTokenAsOptionValueIsConsumedInsteadOfPrintingHelp()
    {
        var line = CommandRegistry.Create(root.FullName);
        line.Register("echo {--prefix=} {--dry}", "Echo prefix", (args, writer) =>
            writer.WriteAsync(args.Get("prefix") ?? ""));

        Assert.Equal(0, await line.RunAsync(["echo", "--prefix", "-h"], output, error));
        Assert.Equal("-h", output.ToString());
        Assert.Empty(error.ToString());

        output.GetStringBuilder().Clear();
        Assert.Equal(1, await line.RunAsync(["echo", "--prefix", "--help"], output, error));
        Assert.Empty(output.ToString());
        Assert.NotEmpty(error.ToString());

        output.GetStringBuilder().Clear();
        error.GetStringBuilder().Clear();
        Assert.Equal(0, await line.RunAsync(["echo", "--dry", "-h"], output, error));
        Assert.Contains("Echo prefix", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());

        output.GetStringBuilder().Clear();
        Assert.Equal(0, await line.RunAsync(["echo", "--prefix", "ok", "--help"], output, error));
        Assert.Contains("Echo prefix", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());
    }

    [Fact]
    public async Task GeneratorRejectsDirectoryAndSymlinkCollisionsAndRollsBackOnWriteFailure()
    {
        var line = CommandRegistry.Create(root.FullName);

        // Directory collision at target file path
        var dirCollision = root.CreateSubdirectory(Path.Combine("app", "Modules", "DirHit", "DirHitModule.cs"));
        Assert.Equal(1, await line.RunAsync(["make:module", "DirHit"], output, error));
        Assert.NotEmpty(error.ToString());
        dirCollision.Delete(true);

        // Symlink collision along parent path
        var target = root.CreateSubdirectory("elsewhere");
        var appDir = root.CreateSubdirectory("app");
        var linkPath = Path.Combine(appDir.FullName, "Providers");
        Directory.CreateSymbolicLink(linkPath, target.FullName);
        error.GetStringBuilder().Clear();
        Assert.Equal(1, await line.RunAsync(["make:provider", "Linked"], output, error));
        Assert.NotEmpty(error.ToString());
        Directory.Delete(linkPath);

        // Rollback when writing a later file fails after creating earlier files
        var actionsDir = root.CreateSubdirectory(Path.Combine("app", "Modules", "Rollback", "Actions"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(actionsDir.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                error.GetStringBuilder().Clear();
                Assert.Equal(1, await line.RunAsync(["make:controller", "Rollback", "Check"], output, error));
                Assert.NotEmpty(error.ToString());
                Assert.Empty(root.GetFiles("*.cs", SearchOption.AllDirectories));
            }
            finally
            {
                File.SetUnixFileMode(actionsDir.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }
}
