using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

internal sealed class ConfigPublishCommand(string root) : RuntimeCommand("config:publish {name?} {--all} {--force}")
{
    private static readonly Dictionary<string, (string FileName, Func<string, string> Render)> Templates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["broadcasting"] = ("BroadcastingConfig.cs", static ns => $$"""
            using Larasharp.Framework.Configuration;

            namespace {{ns}}.Config;

            internal static class BroadcastingConfig
            {
                internal static void Configure(ApplicationOptionsBuilder config)
                {
                    // Customize config.Broadcast (Default, Pusher, Redis, WebSocket, EncryptionMasterKey) here.
                    ArgumentNullException.ThrowIfNull(config);
                }
            }
            """),
        ["encryption"] = ("EncryptionConfig.cs", static ns => $$"""
            using Larasharp.Framework.Configuration;

            namespace {{ns}}.Config;

            internal static class EncryptionConfig
            {
                internal static void Configure(ApplicationOptionsBuilder config)
                {
                    // Customize config.Encryption (Cipher, Key, PreviousKeys) here.
                    ArgumentNullException.ThrowIfNull(config);
                }
            }
            """),
        ["hashing"] = ("HashingConfig.cs", static ns => $$"""
            using Larasharp.Framework.Configuration;

            namespace {{ns}}.Config;

            internal static class HashingConfig
            {
                internal static void Configure(ApplicationOptionsBuilder config)
                {
                    // Customize config.Hashing (Driver, Bcrypt, Argon) here.
                    ArgumentNullException.ThrowIfNull(config);
                }
            }
            """),
        ["telemetry"] = ("TelemetryConfig.cs", static ns => $$"""
            using Larasharp.Framework.Configuration;

            namespace {{ns}}.Config;

            internal static class TelemetryConfig
            {
                internal static void Configure(ApplicationOptionsBuilder config)
                {
                    // Customize config.Telemetry (Enabled, Endpoint) here.
                    ArgumentNullException.ThrowIfNull(config);
                }
            }
            """),
    };

    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var name = arguments.Get("name");
        var publishAll = arguments.Has("all");
        var force = arguments.Has("force");
        if (string.IsNullOrWhiteSpace(name) && !publishAll)
        {
            await output.WriteLineAsync(("Available publishable configs: " + string.Join(", ", Templates.Keys.OrderBy(k => k, StringComparer.Ordinal))).AsMemory(), cancellationToken).ConfigureAwait(false);
            return;
        }

        var selected = publishAll
            ? Templates.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray()
            : [ResolveName(name!)];
        var (appNamespace, _) = ProjectRoot.Namespaces(root);
        var configDir = Path.Combine(root, "config");
        Directory.CreateDirectory(configDir);

        foreach (var key in selected)
        {
            var (fileName, render) = Templates[key];
            var target = Path.Combine(configDir, fileName);
            if (File.Exists(target) && !force)
            {
                await output.WriteLineAsync($"Skipped existing config/{fileName} (use --force to overwrite).".AsMemory(), cancellationToken).ConfigureAwait(false);
                continue;
            }
            await File.WriteAllTextAsync(target, render(appNamespace) + "\n", cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"Published config/{fileName}".AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    private static string ResolveName(string name) =>
        Templates.ContainsKey(name)
            ? name
            : throw new ArgumentException($"Unknown publishable config '{name}'. Available: {string.Join(", ", Templates.Keys.OrderBy(k => k, StringComparer.Ordinal))}.", nameof(name));
}
