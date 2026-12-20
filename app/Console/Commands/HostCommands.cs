using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.OpenApi;

namespace Larasharp.App.Console.Commands;

internal sealed class HostCommands(string root)
{
    internal async Task Serve(Arguments arguments, TextWriter output)
    {
        var urls = arguments.Get("urls");
        using var app = Application.Create(urls is null ? [] : ["--urls", urls], root);
        await app.StartAsync().ConfigureAwait(false);
        await app.WaitForShutdownAsync().ConfigureAwait(false);
    }

    internal Task Generate(Arguments arguments, TextWriter output) =>
        RunContract([ContractCommand.Generate, Snapshot(arguments.Get("file"))], output);

    internal Task Check(Arguments arguments, TextWriter output)
    {
        List<string> command = [ContractCommand.Check, "--snapshot", Snapshot(arguments.Get("snapshot"))];
        if (arguments.Get("released") is { } released)
            command.AddRange(["--released", Path.GetFullPath(released, root)]);
        return RunContract(command, output);
    }

    private string Snapshot(string? file) => Path.GetFullPath(file ?? ContractConsole.SnapshotPath, root);

    private static async Task RunContract(IReadOnlyList<string> command, TextWriter output)
    {
        using var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        if (await ContractCommand.RunAsync(command, output, error, CancellationToken.None).ConfigureAwait(false) != 0)
            throw new InvalidDataException(error.ToString().TrimEnd());
    }
}
