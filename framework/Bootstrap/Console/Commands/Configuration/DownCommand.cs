using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using System.Globalization;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

internal sealed class DownCommand(string root) : RuntimeCommand("down {--secret=} {--retry=} {--status=503} {--message=} {--except=*}")
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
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
        new FileMaintenanceMode(root).Activate(payload);
        await output.WriteLineAsync("Application is now in maintenance mode.".AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static int ParsePositiveInt(string raw, string name) =>
        int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : throw new ArgumentException($"Invalid {name} value: {raw}", name);
}
