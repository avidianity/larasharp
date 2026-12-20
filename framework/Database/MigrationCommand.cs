using Larasharp.Framework.Support;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Larasharp.Framework.Database;

public static class MigrationCommand
{
    private const string Stamp = "yyyyMMddHHmmss";

    public static async Task<string> RunAsync(string[] args, string connectionString, string? environment,
        string? directory = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args is ["make:migration", var name])
            return Create(Path.Combine(directory ?? "database", "migrations"), name);
        directory ??= Path.Combine(AppContext.BaseDirectory, "database");
        var folder = Path.Combine(directory, "migrations");
        ValidateCommand(args, environment);
        var source = NpgsqlDataSource.Create(connectionString);
        await using var sourceLifetime = source.ConfigureAwait(false);
        return await SqlSession.RunAsync(source, "migration", Guid.NewGuid().ToString("N"),
            session => ApplyAsync(session, args[0], folder), directory, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateCommand(string[] args, string? environment)
    {
        if (args is not ["migrate" or "migrate:status" or "migrate:fresh" or "db:seed"])
            throw new ArgumentException("Unknown migration command.", nameof(args));
        if (args[0] is "migrate:fresh" or "db:seed" && environment is not ("local" or "testing"))
            throw new InvalidOperationException("Requires local or testing environment.");
    }

    private static string Create(string folder, string name)
    {
        ValidateName(name);
        Directory.CreateDirectory(folder);
        var file = new Clock().Now().ToString(Stamp, CultureInfo.InvariantCulture) + "_" + name + ".sql";
        using var stream = File.Open(Path.Combine(folder, file), FileMode.CreateNew);
        return file;
    }

    private static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new ArgumentException("Use letters, digits and underscores.", nameof(name));
    }

    private static async Task<string> ApplyAsync(SqlSession session, string command, string folder)
    {
        await session.ExecuteAsync("lock").ConfigureAwait(false);
        if (command == "migrate:fresh")
            await session.ExecuteAsync("fresh").ConfigureAwait(false);
        if (command == "db:seed")
        {
            await session.ExecuteAsync("seed").ConfigureAwait(false);
            return "Seeded";
        }

        var files = Directory.GetFiles(folder, "*.sql").Order(StringComparer.Ordinal).Select(Load).ToArray();
        var applied = await ReadAppliedAsync(session, command, files.Length + 1).ConfigureAwait(false);
        Verify(applied, files);
        var batch = (applied.LastOrDefault()?.Batch ?? 0) + 1;
        if (command != "migrate:status")
            await InstallAsync(session, files.Skip(applied.Length), batch).ConfigureAwait(false);
        return string.Join(Environment.NewLine, files.Select((file, index) =>
            file.Name + " " + (applied.ElementAtOrDefault(index)?.Batch.ToString(CultureInfo.InvariantCulture)
                ?? (command == "migrate:status" ? "pending" : batch.ToString(CultureInfo.InvariantCulture)))));
    }

    private static async Task<AppliedMigration[]> ReadAppliedAsync(SqlSession session, string command, int count)
    {
        var exists = await session.QueryAsync("initialized", static reader => reader.GetBoolean(0)).ConfigureAwait(false);
        if (!exists.Single())
        {
            if (command == "migrate:status")
                return [];
            await session.ExecuteAsync("bootstrap").ConfigureAwait(false);
        }
        return (await session.QueryAsync(
            "applied",
            static reader => new AppliedMigration(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)),
            ("count", count)).ConfigureAwait(false)).ToArray();
    }

    private static async Task InstallAsync(SqlSession session, IEnumerable<Migration> pending, int batch)
    {
        foreach (var file in pending)
        {
            await session.ExecuteTextAsync(file.Sql).ConfigureAwait(false);
            await session.ExecuteAsync(
                "record",
                ("name", file.Name),
                ("checksum", file.Checksum),
                ("batch", batch)).ConfigureAwait(false);
        }
        var uncovered = await session.QueryAsync("uncovered", static reader => reader.GetString(0)).ConfigureAwait(false);
        if (uncovered.Count > 0)
            throw new InvalidOperationException("Missing history triggers: " + string.Join(", ", uncovered));
    }

    private static Migration Load(string path)
    {
        var name = Path.GetFileName(path);
        if (name.IndexOf('_', StringComparison.Ordinal) != Stamp.Length ||
            !DateTime.TryParseExact(name.AsSpan(0, Stamp.Length), Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new InvalidDataException(name);
        ValidateName(name[(Stamp.Length + 1)..^4]);
        var sql = File.ReadAllText(path).ReplaceLineEndings("\n");
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        return new(name, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql))), sql);
    }

    private static void Verify(AppliedMigration[] applied, Migration[] files)
    {
        for (var i = 0; i < applied.Length; i++)
        {
            if (i >= files.Length || applied[i].Name != files[i].Name || applied[i].Checksum != files[i].Checksum)
                throw new InvalidDataException("Migration drift: " + applied[i].Name);
        }
    }

    private sealed record Migration(string Name, string Checksum, string Sql);
}
