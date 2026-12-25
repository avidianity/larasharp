using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Console;
using Larasharp.Framework.Mail;
using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

internal sealed class AboutCommand(string root) : RuntimeCommand("about {--only=} {--json}")
{
    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var options = Definition.LoadConfiguration(root, allowSample: true);
        var maintenance = await InspectAsync(options, cancellationToken).ConfigureAwait(false);
        var sections = ParseSections(arguments.Get("only"));
        if (arguments.Has("json"))
        {
            await output.WriteLineAsync(FormatJson(options, maintenance, sections).AsMemory(), cancellationToken).ConfigureAwait(false);
            return;
        }

        await output.WriteLineAsync($"{options.App.Name} ({options.App.Environment}) [{options.FileName}]".AsMemory(), cancellationToken).ConfigureAwait(false);
        if (sections.Contains("environment"))
            await WriteSectionAsync(output, "Environment", EnvironmentEntries(options, maintenance), cancellationToken).ConfigureAwait(false);
        if (sections.Contains("drivers"))
            await WriteSectionAsync(output, "Drivers", DriverEntries(options), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks the settings and reads the maintenance state. The host is built but never started, so no provider boots and no worker runs.</summary>
    private async Task<bool> InspectAsync(ApplicationOptions options, CancellationToken cancellationToken)
    {
        using var host = ConsoleHost.Build(Definition, root, options, validateMultiServer: false, command: null);
        await new ConfigurationServiceProvider(options).BootAsync(host.Services, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(options.App.MaintenanceDriver, "cache", StringComparison.Ordinal))
            return await new FileMaintenanceMode(root).IsActiveAsync(cancellationToken).ConfigureAwait(false);

        var scope = host.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
            return await scope.ServiceProvider.GetRequiredService<IMaintenanceMode>().IsActiveAsync(cancellationToken).ConfigureAwait(false);
    }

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

    private static KeyValuePair<string, string>[] EnvironmentEntries(ApplicationOptions options, bool maintenance) =>
    [
        new("name", options.App.Name),
        new("environment", options.App.Environment),
        .. options.App.Instance.Length == 0 ? Array.Empty<KeyValuePair<string, string>>() : [new("instance", options.App.Instance)],
        new("file", options.FileName),
        new("debug", options.App.Debug ? "enabled" : "disabled"),
        new("timezone", options.App.Timezone),
        new("locale", options.App.Locale),
        new("maintenance", maintenance ? "down" : "up"),
    ];

    /// <summary>The name of a driver can hold a login by mistake.</summary>
    private static KeyValuePair<string, string>[] DriverEntries(ApplicationOptions options) =>
        [.. Drivers(options).Select(static entry => KeyValuePair.Create(entry.Key, ConfigMasking.MaskLogin(entry.Value)))];

    private static KeyValuePair<string, string>[] Drivers(ApplicationOptions options) =>
    [
        new("database", options.DatabaseConfigured ? options.Database.Driver : "unconfigured"),
        new("cache", options.Cache.Store),
        new("queue", options.Queue.Connection),
        new("filesystem", options.Storage.Disk),
        new("mail", options.Settings.Get<MailSettings>().Mailer),
        new("notifications", options.NotificationTransport),
        new("broadcasting", options.Broadcast.Default),
        new("auth", options.Auth.Default),
        new("logging", options.Log.Channel),
        new("maintenance", options.App.MaintenanceDriver),
        new("telemetry", options.Telemetry.Enabled ? "enabled" : "disabled"),
    ];

    private static async Task WriteSectionAsync(TextWriter output, string title, KeyValuePair<string, string>[] entries, CancellationToken token)
    {
        await output.WriteLineAsync($"{title}:".AsMemory(), token).ConfigureAwait(false);
        foreach (var (key, value) in entries)
            await output.WriteLineAsync($"  {key}: {value}".AsMemory(), token).ConfigureAwait(false);
    }

    private static string FormatJson(ApplicationOptions options, bool maintenance, HashSet<string> sections)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (sections.Contains("environment"))
                WriteJsonSection(writer, "environment", EnvironmentEntries(options, maintenance));
            if (sections.Contains("drivers"))
                WriteJsonSection(writer, "drivers", DriverEntries(options));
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
