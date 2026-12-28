using Larasharp.Framework.Queue;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Drivers;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Database;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Support;
using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("about {--only=} {--json}", "Show application name and environment.", ChecksServers = false)]
internal sealed class AboutCommand(string root) : RuntimeCommand
{
    private const string Unknown = "unknown";
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(5);

    internal override bool ReservesStandardOutput => true;

    public override Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        HandleAsync(arguments, new ConsoleOutput(output), cancellationToken);

    internal override async Task HandleAsync(Arguments arguments, ConsoleOutput output, CancellationToken cancellationToken)
    {
        var options = Definition.LoadConfiguration(root, allowSample: true);
        var sections = ParseSections(arguments.Get("only"));
        var (maintenance, drivers) = await InspectAsync(options, sections.Contains("environment"), output.ErrorWriter, cancellationToken).ConfigureAwait(false);
        var writer = output.Writer;
        if (arguments.Has("json"))
        {
            await writer.WriteLineAsync(FormatJson(options, maintenance, drivers, sections).AsMemory(), cancellationToken).ConfigureAwait(false);
            return;
        }

        await writer.WriteLineAsync($"{ConfigMasking.MaskCredentials(options.Get<AppOptions>().Name)} ({options.Get<AppOptions>().Environment}) [{options.FileName}]".AsMemory(), cancellationToken).ConfigureAwait(false);
        if (sections.Contains("environment"))
            await WriteSectionAsync(writer, "Environment", EnvironmentEntries(options, maintenance), cancellationToken).ConfigureAwait(false);
        if (sections.Contains("drivers"))
            await WriteSectionAsync(writer, "Drivers", drivers, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks the settings and reads the maintenance state. The host is built but never started, so no provider boots and no worker runs.</summary>
    private async Task<(string Maintenance, KeyValuePair<string, string>[] Drivers)> InspectAsync(SettingsStore options, bool readsState, TextWriter error, CancellationToken cancellationToken)
    {
        using var host = ConsoleHost.Build(Definition, root, options, Declaration);
        await new ConfigurationServiceProvider(options).BootAsync(host.Services, cancellationToken).ConfigureAwait(false);
        var telemetry = host.Services.GetService<TelemetryStatus>()?.Enabled == true ? "enabled" : "disabled";
        var guard = host.Services.GetRequiredService<AuthOptions>().Guard ?? NullAuthGuard.GuardName;
        var databaseOptions = host.Services.GetRequiredService<DatabaseOptions>();
        var database = databaseOptions.IsConfigured(host.Services)
            ? databaseOptions.ResolveDriverName(host.Services) ?? "unconfigured"
            : "unconfigured";
        var catalog = host.Services.GetRequiredService<DriverCatalog>();
        var drivers = Drivers(options, guard, database, catalog, telemetry);
        if (!readsState)
            return (Unknown, drivers);
        if (!string.Equals(options.Get<AppOptions>().MaintenanceDriver, "cache", StringComparison.Ordinal))
            return (StateName(await new FileMaintenanceMode(root).IsActiveAsync(cancellationToken).ConfigureAwait(false)), drivers);
        return (await ReadSharedStateAsync(host.Services, options.Get<CacheOptions>().Store, error, cancellationToken).ConfigureAwait(false), drivers);
    }

    /// <summary>Reports a store that fails or never answers as unknown. A server serves requests in that case, but this command must not guess.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Every failure of the store means that the state is unknown.")]
    private static async Task<string> ReadSharedStateAsync(IServiceProvider services, string store, TextWriter error, CancellationToken cancellationToken)
    {
        string reason;
        try
        {
            // The store can block while it connects, so it gets its own thread.
            var read = Task.Run(() => IsDownAsync(services, cancellationToken), cancellationToken);
            return StateName(await read.WaitAsync(ReadLimit, services.GetService<TimeProvider>() ?? TimeProvider.System, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception failure) when (failure is not OutOfMemoryException && !cancellationToken.IsCancellationRequested)
        {
            Trace.TraceError("The maintenance state could not be read: {0}", failure);
            reason = failure is TimeoutException ? "did not answer in time" : "could not be read";
        }

        await error.WriteLineAsync($"The maintenance state is unknown, because the cache store '{services.GetRequiredService<DriverCatalog>().MaskDisplay("CACHE_STORE", store)}' {reason}.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return Unknown;
    }

    private static async Task<bool> IsDownAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var scope = services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var mode = scope.ServiceProvider.GetRequiredService<IMaintenanceMode>();
            return mode is CacheMaintenanceMode shared
                ? await shared.ReadAsync(cancellationToken).ConfigureAwait(false) is not null
                : await mode.IsActiveAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static string StateName(bool isDown) => isDown ? "down" : "up";

    private static HashSet<string> ParseSections(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new(["environment", "drivers"], StringComparer.OrdinalIgnoreCase);
        var selected = new HashSet<string>(raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0
            || selected.Any(static section =>
                !section.Equals("environment", StringComparison.OrdinalIgnoreCase)
                && !section.Equals("drivers", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException($"Unknown about section '{raw}'.", nameof(raw));
        }

        return selected;
    }

    private static KeyValuePair<string, string>[] EnvironmentEntries(SettingsStore options, string maintenance) =>
    [
        new("name", ConfigMasking.MaskCredentials(options.Get<AppOptions>().Name)),
        new("environment", options.Get<AppOptions>().Environment),
        .. options.Get<AppOptions>().Instance.Length == 0 ? Array.Empty<KeyValuePair<string, string>>() : [new("instance", ConfigMasking.MaskCredentials(options.Get<AppOptions>().Instance))],
        new("file", options.FileName),
        new("debug", options.Get<AppOptions>().Debug ? "enabled" : "disabled"),
        new("timezone", options.Get<AppOptions>().Timezone),
        new("locale", options.Get<AppOptions>().Locale),
        new("fallback_locale", options.Get<AppOptions>().FallbackLocale),
        new("log_level", options.Get<LogOptions>().DefaultLevel.ToString()),
        new("maintenance", maintenance),
    ];

    private static KeyValuePair<string, string>[] Drivers(SettingsStore options, string guard, string database, DriverCatalog catalog, string telemetry) =>
    [
        new("database", database == "unconfigured" ? database : catalog.MaskDisplay("DB_CONNECTION", database)),
        new("cache", catalog.MaskDisplay("CACHE_STORE", options.Get<CacheOptions>().Store)),
        new("queue", catalog.MaskDisplay("QUEUE_CONNECTION", options.Get<QueueOptions>().Connection)),
        new("filesystem", catalog.MaskDisplay("FILESYSTEM_DISK", options.Get<StorageOptions>().Disk)),
        new("mail", catalog.MaskDisplay("MAIL_MAILER", options.Get<MailSettings>().Mailer)),
        new("notifications", catalog.MaskDisplay("NOTIFICATION_TRANSPORT", options.Get<NotificationSettings>().Transport)),
        new("broadcasting", catalog.MaskDisplay("BROADCAST_CONNECTION", options.Get<BroadcastOptions>().Default)),
        new("auth", catalog.MaskDisplay("AUTH_GUARD", guard)),
        new("logging", catalog.MaskDisplay("LOG_CHANNEL", options.Get<LogOptions>().Channel)),
        new("maintenance", catalog.MaskDisplay("MAINTENANCE_DRIVER", options.Get<AppOptions>().MaintenanceDriver)),
        new("telemetry", telemetry),
    ];

    private static async Task WriteSectionAsync(TextWriter output, string title, KeyValuePair<string, string>[] entries, CancellationToken token)
    {
        await output.WriteLineAsync($"{title}:".AsMemory(), token).ConfigureAwait(false);
        foreach (var (key, value) in entries)
            await output.WriteLineAsync($"  {key}: {value}".AsMemory(), token).ConfigureAwait(false);
    }

    private static string FormatJson(SettingsStore options, string maintenance, KeyValuePair<string, string>[] drivers, HashSet<string> sections)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (sections.Contains("environment"))
                WriteJsonSection(writer, "environment", EnvironmentEntries(options, maintenance));
            if (sections.Contains("drivers"))
                WriteJsonSection(writer, "drivers", drivers);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteJsonSection(Utf8JsonWriter writer, string name, KeyValuePair<string, string>[] entries)
    {
        writer.WriteStartObject(name);
        foreach (var (key, value) in entries)
            writer.WriteString(key, value);
        writer.WriteEndObject();
    }
}
