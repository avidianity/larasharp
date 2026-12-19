using Larasharp.Host.Bootstrap;
using Larasharp.Platform.Cache;
using Larasharp.Platform.Configuration;
using Larasharp.Platform.Console;
using Larasharp.Platform.Database;
using Larasharp.Platform.Logging;
using Larasharp.Platform.Support;
using Npgsql;
using StackExchange.Redis;

namespace Larasharp.Host.Console.Commands;

internal static class RuntimeCommands
{
    internal static void Register(CommandLine line, string root)
    {
        var messages = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "lang", "en", "runtime.txt"))
            .Select(row => row.Split(' ', 2)).ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
        foreach (var name in messages.Keys.Where(key => key != "failed"))
        {
            var signature = QueueCommands.Signature(name);
            line.Register(signature, messages[name], async (args, output) =>
            {
                try
                {
                    await ExecuteAsync(root, name, args, output).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException
                    or InvalidOperationException or UnauthorizedAccessException or NpgsqlException or RedisException
                    or FormatException or TimeoutException)
                {
                    throw new InvalidDataException(messages["failed"]);
                }
            });
        }
    }

    private static async Task ExecuteAsync(string root, string name, Arguments args, TextWriter output)
    {
        var directory = Path.Combine(root, "database");
        if (name == "env:init")
        {
            EnvironmentFile.Initialize(root);
            return;
        }
        if (name == "make:migration")
        {
            await output.WriteLineAsync(await MigrationCommand.RunAsync([name, args.Get("name")!], "", null, directory)
                .ConfigureAwait(false)).ConfigureAwait(false);
            return;
        }
        var options = name == "about" && !File.Exists(Path.Combine(root, ".env"))
            ? ApplicationOptions.LoadLocalDefaults(root)
            : EnvironmentFile.Load(root);
        if (name.StartsWith("queue:", StringComparison.Ordinal) || name.StartsWith("schedule:", StringComparison.Ordinal)
            || name == "event:list")
        {
            await QueueCommands.RunCommandAsync(name, args, output, options, root).ConfigureAwait(false);
            return;
        }
        await RunUtilityAsync(name, root, options, output).ConfigureAwait(false);
    }

    private static async Task RunUtilityAsync(string name, string root, ApplicationOptions options, TextWriter output)
    {
        switch (name)
        {
            case "about":
                await output.WriteLineAsync($"{options.App.Name} ({options.App.Environment})").ConfigureAwait(false);
                break;
            case "config:show":
                foreach (var pair in options.Display.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    await output.WriteLineAsync($"{pair.Key}={pair.Value}").ConfigureAwait(false);
                break;
            case "pail":
                await FollowAsync(root, output).ConfigureAwait(false);
                break;
            case "cache:clear":
                await ClearAsync(root, options).ConfigureAwait(false);
                break;
            default:
                var result = await MigrationCommand.RunAsync([name], RuntimeSetup.ConnectionString(options),
                    options.App.Environment, Path.Combine(root, "database")).ConfigureAwait(false);
                await output.WriteLineAsync(result).ConfigureAwait(false);
                break;
        }
    }

    private static async Task ClearAsync(string root, ApplicationOptions options)
    {
        var services = new ServiceCollection();
        services.AddScoped<Clock>();
        RuntimeSetup.AddDrivers(services, root, options);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var scoped = scope.ServiceProvider;
        await RuntimeSetup.InitializeCacheAsync(scoped.GetRequiredService<CacheBackend>()).ConfigureAwait(false);
        await scoped.GetRequiredService<CacheStore>().ClearAsync().ConfigureAwait(false);
    }

    private static async Task FollowAsync(string root, TextWriter output)
    {
        using var files = new LogFiles(Path.Combine(root, "storage", "logs"), new Clock());
        using var cancellation = new CancellationTokenSource();
        void Stop(object? sender, ConsoleCancelEventArgs args)
        {
            args.Cancel = true;
            cancellation.Cancel();
        }
        System.Console.CancelKeyPress += Stop;
        try
        {
            await files.PailAsync(output, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            System.Console.CancelKeyPress -= Stop;
        }
    }
}
