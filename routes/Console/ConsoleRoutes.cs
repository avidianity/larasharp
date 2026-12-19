using Larasharp.Host.Bootstrap;
using Larasharp.Host.Console.Commands;
using Larasharp.Platform.Console;
using Larasharp.Platform.OpenApi;

namespace Larasharp.Host.Routes.Console;

internal sealed class ConsoleRoutes(string root)
{
    internal void Register(CommandLine line)
    {
        RuntimeCommands.Register(line, root);
        line.Register("contract:generate {file?}", CommandLine.Message(ContractCommand.Generate), Generate);
        line.Register("contract:check {--snapshot=} {--released=}", CommandLine.Message(ContractCommand.Check), Check);
        line.Register("serve {--urls=}", CommandLine.Message("serve"), Serve);
    }

    private async Task Serve(Arguments arguments, TextWriter output)
    {
        var urls = arguments.Get("urls");
        using var app = Api.Create(urls is null ? [] : ["--urls", urls], root);
        await app.StartAsync().ConfigureAwait(false);
        await app.WaitForShutdownAsync().ConfigureAwait(false);
    }

    private Task Generate(Arguments arguments, TextWriter output) =>
        RunContract([ContractCommand.Generate, Snapshot(arguments.Get("file"))], output);

    private Task Check(Arguments arguments, TextWriter output)
    {
        List<string> command = [ContractCommand.Check, "--snapshot", Snapshot(arguments.Get("snapshot"))];
        if (arguments.Get("released") is { } released)
            command.AddRange(["--released", Path.GetFullPath(released, root)]);
        return RunContract(command, output);
    }

    private string Snapshot(string? file) => Path.GetFullPath(file ?? Contract.SnapshotPath, root);

    private static async Task RunContract(IReadOnlyList<string> command, TextWriter output)
    {
        using var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        if (await ContractCommand.RunAsync(command, output, error, CancellationToken.None).ConfigureAwait(false) != 0)
            throw new InvalidDataException(error.ToString().TrimEnd());
    }
}
