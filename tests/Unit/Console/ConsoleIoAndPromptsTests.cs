using Larasharp.Framework.Console;
using Larasharp.Framework.Console.IO;
using Larasharp.Tests.Support.Core;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class ConsoleIoAndPromptsTests
{
    private static readonly string[] TableHeaders = ["Name", "Role"];
    private static readonly string[][] TableRows = [["Ada", "Admin"], ["Lin"]];
    private static readonly string[] ProgressItems = ["a", "b"];
    private static readonly string[] EnvChoices = ["local", "staging", "production"];

    [Fact]
    public async Task ConsoleOutputFormatsLinesTablesAndProgressBars()
    {
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        var output = new ConsoleOutput(stdout, stderr);

        output.Line("plain");
        output.Info("ready");
        output.Comment("note");
        output.Question("why?");
        output.Warn("careful");
        output.Error("failed");
        output.NewLine(2);
        output.Table(TableHeaders, TableRows);

        Assert.Throws<ArgumentOutOfRangeException>(() => output.NewLine(-1));
        Assert.Throws<ArgumentException>(() => output.Table([], []));

        var outText = stdout.ToString();
        Assert.Contains("plain", outText, StringComparison.Ordinal);
        Assert.Contains("[INFO] ready", outText, StringComparison.Ordinal);
        Assert.Contains("[COMMENT] note", outText, StringComparison.Ordinal);
        Assert.Contains("[QUESTION] why?", outText, StringComparison.Ordinal);
        Assert.Contains("[WARN] careful", outText, StringComparison.Ordinal);
        Assert.Contains("| Name | Role  |", outText, StringComparison.Ordinal);
        Assert.Contains("| Ada  | Admin |", outText, StringComparison.Ordinal);
        Assert.Contains("| Lin  |       |", outText, StringComparison.Ordinal);
        Assert.Contains("[ERROR] failed", stderr.ToString(), StringComparison.Ordinal);

        using var progressWriter = new StringWriter(CultureInfo.InvariantCulture);
        var progressOutput = new ConsoleOutput(progressWriter);
        var processed = new List<string>();
        await progressOutput.WithProgressBarAsync(ProgressItems, (item, _) =>
        {
            processed.Add(item);
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken);
        Assert.Equal(ProgressItems, processed);
        Assert.Contains("1/2 (50%)", progressWriter.ToString(), StringComparison.Ordinal);
        Assert.Contains("2/2 (100%)", progressWriter.ToString(), StringComparison.Ordinal);

        using var emptyWriter = new StringWriter(CultureInfo.InvariantCulture);
        await new ConsoleOutput(emptyWriter).WithProgressBarAsync(Array.Empty<string>(), (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken);
        Assert.Contains("0/0 (100%)", emptyWriter.ToString(), StringComparison.Ordinal);

        var bar = new ConsoleProgressBar(emptyWriter, 3, width: 10);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConsoleProgressBar(emptyWriter, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConsoleProgressBar(emptyWriter, 1, width: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => bar.Advance(-1));
        bar.Advance(5);
        Assert.Equal(3, bar.Current);
        bar.Finish();
        Assert.Equal(3, bar.Total);
    }

    [Fact]
    public void ConsoleInputHandlesInteractiveAndNonInteractivePrompts()
    {
        using var outWriter = new StringWriter(CultureInfo.InvariantCulture);
        using var reader = new StringReader("Taylor\n\nmaybe\nyes\nno\n\nbad\n1\nPRODUCTION\n\nsuper-secret\n");
        var input = new ConsoleInput(reader, outWriter, interactive: true);

        Assert.Equal("Taylor", input.Ask("Name"));
        Assert.Equal("fallback", input.Ask("Region", "fallback"));
        Assert.True(input.Confirm("Continue?", defaultValue: false));
        Assert.False(input.Confirm("Delete?", defaultValue: true));
        Assert.True(input.Confirm("Default yes?", defaultValue: true));
        Assert.Equal("staging", input.Choice("Environment", EnvChoices, defaultIndex: 0));
        Assert.Equal("production", input.Choice("Environment", EnvChoices));
        Assert.Equal("local", input.Choice("Environment", EnvChoices, defaultIndex: 0));
        Assert.Equal("super-secret", input.Secret("Token"));

        Assert.Contains("Please answer yes or no.", outWriter.ToString(), StringComparison.Ordinal);
        Assert.Contains("Invalid choice 'bad'.", outWriter.ToString(), StringComparison.Ordinal);

        using var secretOut = new StringWriter(CultureInfo.InvariantCulture);
        var customSecret = new ConsoleInput(TextReader.Null, secretOut, interactive: true, secretReader: () => "masked-value");
        Assert.Equal("masked-value", customSecret.Secret("Password"));

        using var eofOut = new StringWriter(CultureInfo.InvariantCulture);
        var eofInput = new ConsoleInput(TextReader.Null, eofOut, interactive: true);
        Assert.Equal("local", eofInput.Choice("Env", EnvChoices, defaultIndex: 0));
        Assert.Throws<InvalidDataException>(() => eofInput.Choice("Env", EnvChoices));
        Assert.Throws<ArgumentException>(() => eofInput.Choice("Env", []));
        Assert.Throws<ArgumentOutOfRangeException>(() => eofInput.Choice("Env", EnvChoices, defaultIndex: 5));

        var quiet = new ConsoleInput(TextReader.Null, eofOut, interactive: false);
        Assert.Equal("def", quiet.Ask("Name", "def"));
        Assert.Equal(string.Empty, quiet.Ask("Name"));
        Assert.True(quiet.Confirm("Proceed?", defaultValue: true));
        Assert.Equal("staging", quiet.Choice("Env", EnvChoices, defaultIndex: 1));
        Assert.Throws<InvalidDataException>(() => quiet.Choice("Env", EnvChoices));
        Assert.Equal(string.Empty, quiet.Secret("Secret"));
    }

    [Fact]
    public async Task ConsoleContextExposesArgumentsOptionsAndInteractiveInput()
    {
        using var workspace = new TempWorkspace();
        var registry = CommandRegistry.Create(workspace.Root, source: false);
        registry.Register("app:ask {name} {--tag=*}", "Interactive", context =>
        {
            var answer = context.Input.Ask("Confirm name", context.Argument("name"));
            context.Output.Info($"{answer}:{string.Join(',', context.OptionsOf("tag"))}");
            return Task.FromResult(CommandExitCodes.Success);
        });

        using var reader = new StringReader("Custom\n");
        var result = await registry.CallAsync(
            "app:ask",
            ["Initial", "--tag=one", "--tag=two"],
            reader,
            TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded);
        Assert.Contains("[INFO] Custom:one,two", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadMaskedSecretHandlesBackspaceControlKeysAndSuppressesEcho()
    {
        var keys = new Queue<ConsoleKeyInfo>(
        [
            new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false),
            new ConsoleKeyInfo('s', ConsoleKey.S, false, false, false),
            new ConsoleKeyInfo('x', ConsoleKey.X, false, false, false),
            new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false),
            new ConsoleKeyInfo('\0', ConsoleKey.LeftArrow, false, false, false),
            new ConsoleKeyInfo('\t', ConsoleKey.Tab, false, false, false),
            new ConsoleKeyInfo('e', ConsoleKey.E, false, false, false),
            new ConsoleKeyInfo('c', ConsoleKey.C, false, false, false),
            new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false),
        ]);
        using var output = new StringWriter(CultureInfo.InvariantCulture);

        var secret = ConsoleInput.ReadMaskedSecret(() => keys.Dequeue(), output);

        Assert.Equal("sec", secret);
        Assert.Equal(Environment.NewLine, output.ToString());
    }
}
