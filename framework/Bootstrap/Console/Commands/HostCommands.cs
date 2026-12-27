using Microsoft.Extensions.Logging.Console;
using Larasharp.Framework.Console;
using Larasharp.Framework.OpenApi;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

internal sealed class HostCommands(ApplicationDefinition definition, string root)
{
    internal async Task Serve(Arguments arguments, TextWriter output)
    {
        var urls = arguments.Get("urls");
        try
        {
            // The command prints startup failures. Keep the health checks visible and avoid the host's duplicate stack trace.
            var started = false;
            var setup = new ApplicationBuilderOptions
            {
                Services = services => services.PostConfigure<LoggerFilterOptions>(options =>
                    options.Rules.Add(new LoggerFilterRule(typeof(ConsoleLoggerProvider).FullName,
                        "Microsoft.Extensions.Hosting.Internal.Host", options.MinLevel, (_, _, _) => started))),
            };
            var app = definition.CreateWeb(urls is null ? [] : ["--urls", urls], setup, root);
            await using var lifetime = app.ConfigureAwait(false);
            await app.StartAsync().ConfigureAwait(false);
            started = true;
            await app.WaitForShutdownAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is FormatException or InvalidOperationException)
        {
            throw new InvalidDataException(error.Message, error);
        }
    }

    internal Task Generate(Arguments arguments, TextWriter output) =>
        RunContract([ContractCommand.Generate, Snapshot(arguments.Get("file"))], output);

    internal Task Check(Arguments arguments, TextWriter output)
    {
        List<string> command = [ContractCommand.Check, "--snapshot", Snapshot(arguments.Get("snapshot"))];
        if (arguments.Get("released") is { } released)
            command.AddRange(["--released", ResolvePath(released)]);
        return RunContract(command, output);
    }

    internal Task RouteList(Arguments arguments, TextWriter output) =>
        RouteListRenderer.WriteAsync(
            definition,
            arguments.Get("method"),
            arguments.Get("path"),
            arguments.Has("json"),
            output,
            CancellationToken.None);

    private string Snapshot(string? file) => ResolvePath(file ?? ContractConsole.SnapshotPath);

    private string ResolvePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidDataException("Path must not be empty.");
        return Path.GetFullPath(path, root);
    }

    private async Task RunContract(IReadOnlyList<string> command, TextWriter output)
    {
        using var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        if (await ContractCommand.RunAsync(definition, command, output, error, CancellationToken.None).ConfigureAwait(false) != 0)
            throw new InvalidDataException(error.ToString().TrimEnd());
    }
}
