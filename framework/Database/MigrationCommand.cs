using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database;

public static class MigrationCommand
{
    private static readonly FrozenDictionary<string, Func<MigrationRunner, MigrationOptions, CancellationToken, Task<string>>> Commands =
        new Dictionary<string, Func<MigrationRunner, MigrationOptions, CancellationToken, Task<string>>>(StringComparer.Ordinal)
        {
            ["migrate"] = (runner, options, ct) => runner.MigrateAsync(options, ct),
            ["migrate:status"] = (runner, _, ct) => runner.StatusAsync(ct),
            ["migrate:rollback"] = (runner, options, ct) => runner.RollbackAsync(options, ct),
            ["migrate:reset"] = (runner, options, ct) => runner.ResetAsync(options, ct),
            ["migrate:refresh"] = (runner, options, ct) => runner.RefreshAsync(options, ct),
            ["migrate:fresh"] = (runner, options, ct) => runner.FreshAsync(options, ct),
            ["db:wipe"] = (runner, options, ct) => runner.WipeAsync(options, ct),
            ["db:seed"] = (runner, options, ct) => runner.SeedAsync(options, ct),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<string> Destructive =
        new[] { "migrate:rollback", "migrate:fresh", "db:wipe", "db:seed", "migrate:reset", "migrate:refresh" }
            .ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> Prohibitable =
        new[] { "migrate:fresh", "db:wipe", "migrate:reset", "migrate:refresh" }
            .ToFrozenSet(StringComparer.Ordinal);

    public static Task<string> RunAsync(
        string[] args,
        string connectionString,
        string? environment,
        string? directory = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(args, connectionString, environment, directory, options: null, seeders: null, cancellationToken);

    public static Task<string> RunAsync(
        string[] args,
        string connectionString,
        string? environment,
        string? directory,
        MigrationOptions? options,
        CancellationToken cancellationToken = default) =>
        RunAsync(args, connectionString, environment, directory, options, seeders: null, cancellationToken);

    public static Task<string> RunAsync(
        string[] args,
        string connectionString,
        string? environment,
        string? directory,
        MigrationOptions? options,
        IReadOnlyDictionary<string, ISeeder>? seeders,
        CancellationToken cancellationToken = default) =>
        RunAsync(args, connectionString, environment, directory, options, seeders, driver: null, cancellationToken);

    public static async Task<string> RunAsync(
        string[] args,
        IDatabaseManager manager,
        string? environment,
        string? directory = null,
        MigrationOptions? options = null,
        IReadOnlyDictionary<string, ISeeder>? seeders = null,
        string? connectionName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(manager);
        var effectiveOptions = manager.DestructiveCommandsProhibited
            ? (options ?? MigrationOptions.Default) with { ProhibitDestructive = true }
            : options;
        return await ExecuteAsync(
            args,
            environment,
            directory,
            effectiveOptions,
            () => Connect().Driver.Name,
            (handler, parsed, resolvedDir) => handler(new MigrationRunner(Connect(), resolvedDir, seeders), parsed, cancellationToken)).ConfigureAwait(false);

        IDatabaseConnection Connect() =>
            string.IsNullOrWhiteSpace(connectionName) ? manager.CentralConnection() : manager.Connection(connectionName);
    }

    /// <summary>Runs a command on an open connection, which stays open.</summary>
    public static Task<string> RunAsync(
        string[] args,
        IDatabaseConnection connection,
        string? environment,
        string? directory = null,
        MigrationOptions? options = null,
        IReadOnlyDictionary<string, ISeeder>? seeders = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(connection);
        return ExecuteAsync(
            args,
            environment,
            directory,
            options,
            () => connection.Driver.Name,
            (handler, parsed, resolvedDir) => handler(new MigrationRunner(connection, resolvedDir, seeders), parsed, cancellationToken));
    }

    public static Task<string> RunAsync(
        string[] args,
        string connectionString,
        string? environment,
        string? directory,
        MigrationOptions? options,
        IReadOnlyDictionary<string, ISeeder>? seeders,
        IDatabaseDriver? driver,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        return ExecuteAsync(
            args,
            environment,
            directory,
            options,
            () => driver?.Name ?? "pgsql",
            async (handler, parsed, resolvedDir) =>
            {
                var resolvedDriver = driver ?? new PostgresDatabaseDriver();
                var connOptions = DatabaseConnectionOptions.FromConnectionString("migration", resolvedDriver.Name, connectionString);
                var source = resolvedDriver.CreateDataSource(connOptions, useReadReplica: false);
                var connection = new DatabaseConnection("migration", resolvedDriver, source, directory: resolvedDir);
                await using (connection.ConfigureAwait(false))
                    return await handler(new MigrationRunner(connection, resolvedDir, seeders), parsed, cancellationToken).ConfigureAwait(false);
            });
    }

    public static async Task<string> RunAsync(
        string[] args,
        DatabaseConnectionOptions connectionOptions,
        IDatabaseDriver driver,
        string? environment,
        string? directory = null,
        MigrationOptions? options = null,
        IReadOnlyDictionary<string, ISeeder>? seeders = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(connectionOptions);
        ArgumentNullException.ThrowIfNull(driver);
        return await ExecuteAsync(
            args,
            environment,
            directory,
            options,
            () => driver.Name,
            async (handler, parsed, resolvedDir) =>
            {
                var source = driver.CreateDataSource(connectionOptions, useReadReplica: false);
                var connection = new DatabaseConnection(connectionOptions.Name, driver, source, directory: resolvedDir);
                await using (connection.ConfigureAwait(false))
                    return await handler(new MigrationRunner(connection, resolvedDir, seeders), parsed, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
    }

    private static Task<string> ExecuteAsync(
        string[] args,
        string? environment,
        string? directory,
        MigrationOptions? options,
        Func<string> resolveDriver,
        Func<Func<MigrationRunner, MigrationOptions, CancellationToken, Task<string>>, MigrationOptions, string, Task<string>> invoke)
    {
        if (args.Length == 0)
            throw MigrationFailure.MarkSafe(new ArgumentException("Unknown migration command.", nameof(args)));
        if (args[0] == "make:migration")
            return Task.FromResult(RunMakeMigration(args, directory, resolveDriver()));
        var handler = ResolveHandler(args);
        var parsed = ParseOptions(args, options);
        if (parsed.Seed && args[0] is not ("migrate:fresh" or "migrate:refresh"))
        {
            throw MigrationFailure.MarkSafe(new ArgumentException(
                $"Option '--seed' is not supported by '{args[0]}'. Use 'migrate:fresh --seed', 'migrate:refresh --seed', or 'db:seed'.",
                nameof(args)));
        }
        EnsureEnvironmentAllowed(args[0], environment, parsed);
        var resolvedDirectory = directory ?? Path.Combine(AppContext.BaseDirectory, "database");
        return invoke(handler, parsed, resolvedDirectory);
    }

    private static Func<MigrationRunner, MigrationOptions, CancellationToken, Task<string>> ResolveHandler(string[] args) =>
        Commands.TryGetValue(args[0], out var handler)
            ? handler
            : throw MigrationFailure.MarkSafe(new ArgumentException("Unknown migration command.", nameof(args)));

    private static void EnsureEnvironmentAllowed(string command, string? environment, MigrationOptions options)
    {
        if (options.ProhibitDestructive && Prohibitable.Contains(command))
            throw MigrationFailure.MarkSafe(new InvalidOperationException("Destructive database commands are prohibited."));
        if (Destructive.Contains(command) && !options.Force && environment is not ("local" or "testing"))
            throw MigrationFailure.MarkSafe(new InvalidOperationException("Requires local or testing environment."));
    }

    private static string RunMakeMigration(string[] args, string? directory, string driver)
    {
        if (args.Length is < 2 or > 3 || (args.Length == 3 && args[2] != "--down"))
            throw MigrationFailure.MarkSafe(new ArgumentException("Unknown migration command.", nameof(args)));
        var normalized = SqlFileCatalog.NormalizeDriver(driver, nameof(driver));
        return MigrationFile.Create(Path.Combine(directory ?? "database", "migrations", normalized), args[1], includeDown: args.Length == 3);
    }

    private static MigrationOptions ParseOptions(string[] args, MigrationOptions? baseOptions)
    {
        var current = baseOptions ?? MigrationOptions.Default;
        for (var i = 1; i < args.Length; i++)
            current = ApplyFlag(current, args[i]) ?? throw MigrationFailure.MarkSafe(new ArgumentException("Unknown migration command.", nameof(args)));
        current.Validate();
        return current;
    }

    private static MigrationOptions? ApplyFlag(MigrationOptions current, string flag)
    {
        if (flag == "--pretend")
            return current with { Pretend = true };
        if (flag == "--force")
            return current with { Force = true };
        if (flag == "--seed")
            return current with { Seed = true };
        if (flag == "--no-history-check")
            return current with { RequireHistoryTriggers = false };
        if (flag.StartsWith("--step=", StringComparison.Ordinal))
        {
            return int.TryParse(flag["--step=".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var step)
                ? current with { Step = step }
                : throw MigrationFailure.MarkSafe(new ArgumentException("Step must be a positive integer.", nameof(flag)));
        }
        if (flag.StartsWith("--class=", StringComparison.Ordinal) && flag.Length > "--class=".Length)
            return current with { SeederClass = flag["--class=".Length..] };
        return null;
    }
}
