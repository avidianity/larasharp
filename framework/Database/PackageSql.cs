using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using System.Data.Common;
using System.Reflection;

namespace Larasharp.Framework.Database;

/// <summary>
/// The SQL files of one package for one database driver. Register it as a singleton, once for each driver. Another package can add the files
/// for a driver of its own in the same way.
/// </summary>
/// <remarks>
/// A query is the resource <c>{Prefix}.{Driver}.{name}.sql</c>. A table is the resource <c>{Prefix}.{Driver}.migrations.{number}_{name}.sql</c>,
/// and the numbers give the order. The name of a migration is unique in the application, because <c>migrations:publish</c> finds it by its name.
/// </remarks>
/// <param name="Package">The package whose code runs the files. It is the same for every driver.</param>
/// <param name="Driver">The name of the driver, such as <c>DB_CONNECTION</c> has it.</param>
/// <param name="Assembly">The assembly with the embedded files.</param>
/// <param name="Prefix">The start of every resource name, before the driver.</param>
public sealed record PackageSql(string Package, string Driver, Assembly Assembly, string Prefix)
{
    internal const string CentralFolder = "database/migrations";
    private const string Extension = ".sql";
    private const string Tables = "migrations.";

    /// <summary>Gets the name of the driver.</summary>
    public string Driver { get; init; } = DatabaseOptions.NormalizeDriverName(Driver);

    /// <summary>Gets the folder where <c>migrations:publish</c> writes the tables, relative to the application and without the driver.</summary>
    public string MigrationFolder { get; init; } = CentralFolder;

    /// <summary>Gets the sentence that <c>migrations:publish</c> prints after it wrote a table of this package. It names the commands to run next.</summary>
    public string NextStep { get; init; } = "Next, run 'migrate'.";

    /// <summary>
    /// Gets a value indicating whether the application needs these files to run. It is false when the application has the package but selected
    /// something else, so that missing files for its database do not stop it.
    /// </summary>
    public bool IsRequired { get; init; } = true;

    /// <summary>Gets the safe instructions to print when a table is missing. Null preserves the original database exception.</summary>
    public string? MissingTableMessage { get; init; }

    /// <summary>Finds the files of a package for every driver that it embeds, so the package does not repeat the names of its folders.</summary>
    /// <param name="package">The package whose code runs the files.</param>
    /// <param name="assembly">The assembly with the embedded files.</param>
    /// <param name="prefix">The start of every resource name, before the driver.</param>
    public static IReadOnlyList<PackageSql> FindAll(string package, Assembly assembly, string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(package);
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return [.. assembly.GetManifestResourceNames()
            .Where(resource => resource.StartsWith(prefix + ".", StringComparison.Ordinal) && resource.EndsWith(Extension, StringComparison.Ordinal))
            .Select(resource => resource[(prefix.Length + 1)..].Split('.')[0])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(driver => new PackageSql(package, driver, assembly, prefix))];
    }

    private string Start => $"{Prefix}.{Driver}.";

    /// <summary>
    /// Runs the files on a connection, and joins its transaction. Use <see cref="PackageSqlFiles"/> instead when the package supports more than
    /// one driver.
    /// </summary>
    /// <exception cref="InvalidDataException">The connection has another driver.</exception>
    public EmbeddedSql On(IDatabaseConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Supports(connection.Driver.Name) ? new EmbeddedSql(this, connection) : throw NoFiles(Package, connection.Driver.Name);
    }

    /// <summary>Runs the files on connections that the caller opens.</summary>
    public EmbeddedSql On(IDatabaseDriver driver, Func<Func<DbConnection, DbTransaction?, Task>, CancellationToken, Task> open) =>
        new(this, driver, (work, _, cancellationToken) => open(work, cancellationToken));

    /// <summary>Checks whether these files target the given driver.</summary>
    public bool Supports(string driver) => DatabaseOptions.NormalizeDriverName(driver) == Driver;

    /// <summary>Gives the text of one file.</summary>
    internal string Read(string name)
    {
        SqlFileCatalog.ValidateSegment(name, "Expected a query name.", nameof(name));
        return SqlFileCatalog.ReadEmbedded(Assembly, Start + name + Extension);
    }

    /// <summary>Lists the names of the queries, without the tables.</summary>
    internal IEnumerable<string> ListQueries() => ListFiles().Where(static name => !name.StartsWith(Tables, StringComparison.Ordinal));

    /// <summary>Lists the tables in their order, with the name of the migration and the name of the file.</summary>
    internal IEnumerable<(string Name, string File)> ListMigrations() =>
        ListFiles().Where(static name => name.StartsWith(Tables, StringComparison.Ordinal))
            .Select(static file => (Number: NumberOf(file), Name: file[(file.IndexOf('_', StringComparison.Ordinal) + 1)..], File: file))
            .OrderBy(static migration => migration.Number)
            .Select(static migration => (migration.Name, migration.File));

    internal static InvalidDataException NoFiles(string package, string driver) =>
        SettingsError.Of(package, $"has no SQL for the database driver '{driver}'.");

    internal static InvalidDataException NotRegistered(string package) =>
        SettingsError.Of(package, $"is not registered. Register a {nameof(PackageSql)} for it.");

    private static int NumberOf(string file) =>
        int.TryParse(file.AsSpan(Tables.Length, Math.Max(0, file.IndexOf('_', StringComparison.Ordinal) - Tables.Length)), out var number)
            ? number
            : throw new InvalidOperationException($"The embedded migration '{file}' must be named <number>_<name>.sql.");

    private IEnumerable<string> ListFiles() =>
        from resource in Assembly.GetManifestResourceNames()
        where resource.StartsWith(Start, StringComparison.Ordinal) && resource.EndsWith(Extension, StringComparison.Ordinal)
        select resource[Start.Length..^Extension.Length];
}
