using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Snapshots;
using Larasharp.Tests.Unit.Bootstrap;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

/// <summary>
/// Compares every command with the files in <c>Snapshots</c>. The flags are not read from the declaration of a command.
/// Each command runs twice in an application that cannot boot, once with safe settings and once with settings that several servers cannot share.
/// </summary>
[Collection(ConsoleStreamsGroup.Name)]
public sealed class CommandSnapshotTests : IDisposable
{
    private const string Separator = " | ";

    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("commands ");

    public void Dispose() => workspace.Delete(true);

    [Fact]
    public async Task ApplicationCommandsKeepTheirNamesHelpTextsAndFlags()
    {
        var commands = await ListAsync(source: true);
        var published = (await ListAsync(source: false)).Select(static command => command.Name).ToHashSet(StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var command in commands)
        {
            WriteEnvironment(isMultiServer: false);
            var boots = await ReachesBootAsync(command);
            WriteEnvironment(isMultiServer: true);
            var checksServers = boots && !await ReachesBootAsync(command);
            string[] flags = [boots ? "boots" : "", checksServers ? "checks servers" : "", published.Contains(command.Name) ? "" : "source only"];
            lines.Add(command.Text + Separator + string.Join(", ", flags.Where(static flag => flag.Length > 0)));
        }

        SnapshotFile.AssertEqual("tests/Unit/Console/Snapshots/commands.txt", lines);
    }

    [Fact]
    public async Task ControlCommandsKeepTheirNamesAndHelpTexts()
    {
        var standardOutput = System.Console.Out;
        using var output = new StringWriter();
        System.Console.SetOut(output);
        try
        {
            Assert.Equal(0, await CellControl.RunAsync(["list", "--json"], TestContext.Current.CancellationToken));
        }
        finally
        {
            System.Console.SetOut(standardOutput);
        }

        SnapshotFile.AssertEqual("tests/Unit/Console/Snapshots/control-commands.txt", Parse(output.ToString()).Select(static command => command.Text));
    }

    private static Listed[] Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.EnumerateArray().Select(static command => new Listed(
            command.GetProperty("name").GetString()!,
            command.GetProperty("signature").GetString()!,
            command.GetProperty("description").GetString()!))];
    }

    private static ApplicationDefinition Define(BootProbe probe) =>
        ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(() =>
            [.. Packages.All(), probe, new OAuthServiceProvider(), new TenancyServiceProvider(), new CellsTenancyServiceProvider(), new McpServiceProvider()]);

    private async Task<Listed[]> ListAsync(bool source)
    {
        using var output = new StringWriter();
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(0, await Define(new BootProbe()).CreateConsole(workspace.FullName, source).RunAsync(["list", "--json"], output, output, input: null, token).ConfigureAwait(true));
        return Parse(output.ToString());
    }

    /// <summary>The probe boots right after the framework, which checks the settings for several servers, and stops the command there.</summary>
    private async Task<bool> ReachesBootAsync(Listed command)
    {
        var probe = new BootProbe();
        _ = await Record.ExceptionAsync(() => Define(probe).CreateConsole(workspace.FullName)
            .RunAsync([command.Name, .. command.RequiredArguments], TextWriter.Null, TextWriter.Null, input: null, TestContext.Current.CancellationToken)).ConfigureAwait(true);
        return probe.Reached;
    }

    private void WriteEnvironment(bool isMultiServer) => TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["APP_URL"] = "https://app.test",
        ["APP_MULTI_SERVER"] = isMultiServer ? "true" : "false",
        ["CACHE_STORE"] = "array",
        // With the file driver, 'down' and 'up' need no application.
        ["MAINTENANCE_DRIVER"] = "cache",
        ["DB_CONNECTION"] = "sqlite",
        ["DB_DATABASE"] = Path.Combine(workspace.FullName, "commands.sqlite"),
    });

    private sealed record Listed(string Name, string Signature, string Description)
    {
        internal string Text => Signature + Separator + Description;

        internal IEnumerable<string> RequiredArguments =>
            Signature.Split('{').Skip(1).Where(static part => !part.StartsWith('-', StringComparison.Ordinal) && !part.Contains('?', StringComparison.Ordinal)).Select(static _ => "Sample");
    }

    private sealed class BootProbe : IServiceProviderModule
    {
        internal bool Reached { get; private set; }

        public void Register(IServiceCollection services)
        {
        }

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            Reached = true;
            throw new InvalidOperationException("The probe stops the start.");
        }
    }
}
