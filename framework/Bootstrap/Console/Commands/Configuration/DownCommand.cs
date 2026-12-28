using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.IO;
using System.Globalization;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("down {--secret=} {--retry=} {--status=503} {--message=} {--except=*}", "Put the application into maintenance mode.", ChecksServers = false)]
internal sealed class DownCommand(string root) : MaintenanceCommand(root)
{
    internal override async Task HandleAsync(Arguments arguments, ConsoleOutput output, CancellationToken cancellationToken)
    {
        var status = ParsePositiveInt(arguments.Get("status") ?? "503", "status");
        int? retry = arguments.Get("retry") is { } rawRetry ? ParsePositiveInt(rawRetry, "retry") : null;
        var except = arguments.All("except");
        var payload = new MaintenancePayload(
            Status: status,
            RetryAfterSeconds: retry,
            Secret: arguments.Get("secret"),
            Except: except.Count > 0 ? except : null,
            Message: arguments.Get("message"),
            ActivatedAt: DateTimeOffset.UtcNow);
        await ChangeAsync((mode, token) => mode.ActivateAsync(payload, token), output.ErrorWriter, cancellationToken).ConfigureAwait(false);
        await output.Writer.WriteLineAsync("Application is now in maintenance mode.".AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static int ParsePositiveInt(string raw, string name) =>
        int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : throw new ArgumentException($"Invalid {name} value: {raw}", name);
}
