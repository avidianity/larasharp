using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("config:publish {name?} {--all} {--force}", "Publish framework configuration files into config/.", Boots = false, SourceOnly = true)]
internal sealed class ConfigPublishCommand(string root) : RuntimeCommand
{
    private static readonly Dictionary<string, (string FileName, Func<string, string> Render)> Templates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["broadcasting"] = ("BroadcastingConfig.cs", static ns => $$"""
            using Larasharp.Framework.Broadcasting;
            using Larasharp.Framework.Configuration;

            namespace {{ns}}.Config;

            internal static class BroadcastingConfig
            {
                internal static void Configure(SettingsStore settings) =>
                    settings.Change<BroadcastOptions>((broadcast, env) => broadcast with
                    {
                        Default = env.String("BROADCAST_CONNECTION", broadcast.Default),
                        EncryptionMasterKey = env.OptionalSecret("BROADCAST_ENCRYPTION_MASTER_KEY", broadcast.EncryptionMasterKey),
                    });
            }
            """),
        ["encryption"] = ("EncryptionConfig.cs", static ns => $$"""
            using Larasharp.Framework.Configuration;

            namespace {{ns}}.Config;

            internal static class EncryptionConfig
            {
                internal static void Configure(ApplicationOptionsBuilder config, Env env)
                {
                    config.Encryption = config.Encryption with
                    {
                        Cipher = env.String("APP_CIPHER", config.Encryption.Cipher),
                        Key = env.OptionalSecret("APP_KEY") ?? config.Encryption.Key,
                    };
                }
            }
            """),
        ["hashing"] = ("HashingConfig.cs", static ns => $$"""
            using Larasharp.Framework.Configuration;

            namespace {{ns}}.Config;

            internal static class HashingConfig
            {
                internal static void Configure(ApplicationOptionsBuilder config, Env env)
                {
                    config.Hashing = config.Hashing with
                    {
                        Driver = env.String("HASH_DRIVER", config.Hashing.Driver),
                        Bcrypt = config.Hashing.Bcrypt with
                        {
                            Rounds = env.Int("BCRYPT_ROUNDS", config.Hashing.Bcrypt.Rounds),
                            Verify = env.Bool("HASH_VERIFY", config.Hashing.Bcrypt.Verify),
                            Limit = env.OptionalInt("BCRYPT_LIMIT") ?? config.Hashing.Bcrypt.Limit,
                        },
                        Argon = config.Hashing.Argon with
                        {
                            Memory = env.Int("ARGON_MEMORY", config.Hashing.Argon.Memory),
                            Threads = env.Int("ARGON_THREADS", config.Hashing.Argon.Threads),
                            Time = env.Int("ARGON_TIME", config.Hashing.Argon.Time),
                            Verify = env.Bool("HASH_VERIFY", config.Hashing.Argon.Verify),
                        },
                    };
                }
            }
            """),
        ["telemetry"] = ("TelemetryConfig.cs", static ns => $$"""
            using Larasharp.Framework.Configuration;
            using Larasharp.Framework.Telemetry;

            namespace {{ns}}.Config;

            internal static class TelemetryConfig
            {
                internal static void Configure(SettingsStore settings) =>
                    settings.Change<TelemetryOptions>((telemetry, env) => telemetry with
                    {
                        Enabled = env.Bool("OTEL_ENABLED", telemetry.Enabled),
                        Endpoint = env.Uri("OTEL_EXPORTER_OTLP_ENDPOINT", telemetry.Endpoint),
                    });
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
