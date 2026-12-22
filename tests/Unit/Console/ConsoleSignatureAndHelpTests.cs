using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Scheduling;
using System.Globalization;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class ConsoleSignatureAndHelpTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("larasharp-console-sig-");

    public void Dispose() => root.Delete(recursive: true);

    [Fact]
    public async Task ParsesDescriptionsShortcutsDefaultsWithColonsAndMultilineSignatures()
    {
        var registry = CommandRegistry.Create(root.FullName, source: false);
        const string signature = """
            mail:send
                {user : The ID of the user}
                {--Q|queue=default : The queue name}
                {--u|url=http://localhost:8000 : Callback URL}
                {--m|msg=hello world : Greeting text}
                {--v|verbose : Verbose mode}
                {--T|tag=* : Repeated tags}
            """;

        registry.Register(signature, "Send mail", context =>
        {
            context.Output.Line(string.Join('|',
                context.Argument("user"),
                context.Option("queue"),
                context.Option("url"),
                context.Option("msg"),
                context.HasOption("verbose").ToString(CultureInfo.InvariantCulture),
                string.Join(',', context.OptionsOf("tag"))));
            return Task.FromResult(CommandExitCodes.Success);
        });

        var defaults = await registry.CallAsync("mail:send", ["42"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(defaults.Succeeded);
        Assert.Equal("42|default|http://localhost:8000|hello world|False|", defaults.Output.Trim());

        var shortcuts = await registry.CallAsync(
            "mail:send",
            ["7", "-Q", "emails", "-u=https://example.com:8443", "-v", "-T", "a", "-T=b"],
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(shortcuts.Succeeded);
        Assert.Equal("7|emails|https://example.com:8443|hello world|True|a,b", shortcuts.Output.Trim());

        var shortHelpAsValue = await registry.CallAsync(
            "mail:send",
            ["7", "-Q", "-h"],
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(shortHelpAsValue.Succeeded);
        Assert.StartsWith("7|-h|", shortHelpAsValue.Output.Trim(), StringComparison.Ordinal);

        var repeatedScalar = await registry.CallAsync(
            "mail:send",
            ["7", "--queue=first", "--queue=second", "--verbose", "--verbose"],
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(repeatedScalar.Succeeded);
        Assert.Equal("7|second|http://localhost:8000|hello world|True|", repeatedScalar.Output.Trim());

        var optionalDefaultAtEnd = await registry.CallAsync(
            "mail:send",
            ["7", "--queue"],
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(optionalDefaultAtEnd.Succeeded);
        Assert.Equal("7|default|http://localhost:8000|hello world|False|", optionalDefaultAtEnd.Output.Trim());

        var optionalDefaultBeforeOption = await registry.CallAsync(
            "mail:send",
            ["7", "--queue", "--verbose"],
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(optionalDefaultBeforeOption.Succeeded);
        Assert.Equal("7|default|http://localhost:8000|hello world|True|", optionalDefaultBeforeOption.Output.Trim());
    }

    [Theory]
    [InlineData("{arg}")]
    [InlineData("-bad")]
    [InlineData("bad!name")]
    [InlineData("app:run {unclosed")]
    [InlineData("app:run stray {ok}")]
    [InlineData("app:run {--h|host}")]
    [InlineData("app:run {--ab|host}")]
    [InlineData("app:run {--Q|queue} {--Q|quiet}")]
    public void RejectsMalformedCommandNamesShortcutsAndBraces(string signature)
    {
        var registry = CommandRegistry.Create(root.FullName, source: false);
        Assert.Throws<ArgumentException>(() => registry.Register(signature, "Desc", (_, _) => Task.CompletedTask));
    }

    [Fact]
    public async Task SupportsAliasesHiddenCommandsAndStructuredHelp()
    {
        var registry = CommandRegistry.Create(root.FullName, source: false);
        registry.Register(
            "app:sync {target : Target env} {extra?* : Extra targets} {--f|force : Force sync} {--r|retries=3 : Retry count} {--t|tag=* : Tags}",
            "Synchronize state",
            (args, writer) => writer.WriteLineAsync($"sync:{args.Get("target")}:{args.Has("force")}:{args.Get("retries")}"),
            new CommandOptions(Aliases: ["sync", "s"]));
        registry.Register(
            "app:secret-maintenance",
            "Internal maintenance",
            (_, writer) => writer.WriteLineAsync("hidden-ran"),
            new CommandOptions(Hidden: true));

        var byAlias = await registry.CallAsync("sync", ["prod", "-f"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(byAlias.Succeeded);
        Assert.Equal("sync:prod:True:3", byAlias.Output.Trim());

        var hiddenRun = await registry.CallAsync("app:secret-maintenance", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(hiddenRun.Succeeded);
        Assert.Equal("hidden-ran", hiddenRun.Output.Trim());

        var help = await registry.CallAsync("help", ["s"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(help.Succeeded);
        Assert.Contains("Aliases: sync, s", help.Output, StringComparison.Ordinal);
        Assert.Contains("Arguments:", help.Output, StringComparison.Ordinal);
        Assert.Contains("target    Target env (required)", help.Output, StringComparison.Ordinal);
        Assert.Contains("extra    Extra targets (optional, multiple)", help.Output, StringComparison.Ordinal);
        Assert.Contains("Options:", help.Output, StringComparison.Ordinal);
        Assert.Contains("-f, --force    Force sync", help.Output, StringComparison.Ordinal);
        Assert.Contains("-r, --retries=VALUE    Retry count (default: 3)", help.Output, StringComparison.Ordinal);
        Assert.Contains("-t, --tag=VALUE    Tags (multiple)", help.Output, StringComparison.Ordinal);

        var list = await registry.CallAsync("list", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(list.Succeeded);
        Assert.Contains("app:sync", list.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("app:secret-maintenance", list.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FiltersGroupedListByNamespaceAndOutputsJson()
    {
        var registry = CommandRegistry.Create(root.FullName, source: true);
        registry.Register("app:ping", "Ping app", (_, _) => Task.CompletedTask);
        registry.Register("app:hidden", "Hidden app", (_, _) => Task.CompletedTask, new CommandOptions(Hidden: true));

        var makeList = await registry.CallAsync("list", ["make"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(makeList.Succeeded);
        Assert.Contains("make:module", makeList.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("app:ping", makeList.Output, StringComparison.Ordinal);

        var jsonList = await registry.CallAsync("list", ["app", "--json"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(jsonList.Succeeded);
        using var document = JsonDocument.Parse(jsonList.Output);
        var items = document.RootElement.EnumerateArray().ToList();
        var item = Assert.Single(items);
        Assert.Equal("app:ping", item.GetProperty("name").GetString());

        var unknown = await registry.CallAsync("list", ["nope"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(CommandExitCodes.Failure, unknown.ExitCode);
        Assert.Contains("No commands defined in the \"nope\" namespace.", unknown.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsDuplicateOrInvalidAliasesAndBadScheduledSignatures()
    {
        var registry = CommandRegistry.Create(root.FullName, source: false);
        registry.Register("app:one", "One", (_, _) => Task.CompletedTask, new CommandOptions(["one"]));
        Assert.Throws<ArgumentException>(() =>
            registry.Register("app:two", "Two", (_, _) => Task.CompletedTask, new CommandOptions(["one"])));
        Assert.Throws<ArgumentException>(() =>
            registry.Register("app:self", "Self", (_, _) => Task.CompletedTask, new CommandOptions(["app:self"])));
        Assert.Throws<ArgumentException>(() =>
            registry.Register("one", "Collide", (_, _) => Task.CompletedTask));
        Assert.Throws<ArgumentException>(() =>
            registry.Register("app:bad", "Bad", (_, _) => Task.CompletedTask, new CommandOptions(["-bad"])));

        var schedule = new Schedule();
        Assert.Throws<InvalidOperationException>(() => schedule.Command<UnannotatedCommand>());
        Assert.Throws<ArgumentException>(() => schedule.Command<BlankSignatureCommand>());
        Assert.Throws<ArgumentException>(() => registry.Register(new UnannotatedCommand()));
        Assert.Throws<ArgumentException>(() => registry.Register(new BlankSignatureCommand()));
    }

    private sealed class UnannotatedCommand : ICommand
    {
        public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [CommandSignature("   ", "Blank")]
    private sealed class BlankSignatureCommand : ICommand
    {
        public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
