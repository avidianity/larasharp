using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("down {--secret=} {--retry=} {--status=503} {--message=} {--except=*}", "Put the application into maintenance mode.", ChecksServers = false)]
internal sealed class DownCommand(string root) : RuntimeCommand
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
        var options = Definition.LoadConfiguration(root, allowSample: true);
        if (string.Equals(options.Get<AppOptions>().MaintenanceDriver, "cache", StringComparison.Ordinal))
        {
            await ConsoleHost.RunAsync(Definition, root, (services, token) =>
            {
                var mode = services.GetRequiredService<IMaintenanceMode>();
                EnsureSharedCacheMaintenance(mode, options.Get<AppOptions>().MultiServer);
                return mode.ActivateAsync(payload, token);
            }, Declaration, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await new FileMaintenanceMode(root).ActivateAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        await output.WriteLineAsync("Application is now in maintenance mode.".AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    internal static void EnsureSharedCacheMaintenance(IMaintenanceMode mode, bool multiServer)
    {
        if (mode is not CacheMaintenanceMode cache)
            return;
        var required = multiServer ? StoreReach.Everywhere : StoreReach.Machine;
        if (cache.Reach >= required)
            return;
        var scope = multiServer ? "servers" : "processes";
        throw SettingsError.Of("MAINTENANCE_DRIVER=cache", $"requires a cache shared across {scope}. {cache.SingleServerReason} {cache.SingleServerFix}".TrimEnd());
    }

    private static int ParsePositiveInt(string raw, string name) =>
        int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : throw new ArgumentException($"Invalid {name} value: {raw}", name);
}
