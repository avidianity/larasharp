using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Migrations;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

internal static class Checked
{
    private static readonly ExistingCollation Loose = new("public", "loose", true, false);

    private static readonly Dictionary<string, ColumnType> Columns = new(StringComparer.Ordinal)
    {
        ["id"] = ColumnType.BuiltIn("int4"),
        ["name"] = ColumnType.BuiltIn("text"),
        ["nick"] = ColumnType.BuiltIn("varchar"),
        ["state"] = ColumnType.BuiltIn("text"),
        ["kind"] = ColumnType.BuiltIn("text"),
        ["queue"] = ColumnType.BuiltIn("text"),
        ["pattern"] = ColumnType.BuiltIn("text"),
        ["loose"] = ColumnType.BuiltIn("text") with { Collation = Loose },
        ["data"] = ColumnType.BuiltIn("jsonb"),
        ["doc"] = ColumnType.BuiltIn("json"),
        ["docs"] = ColumnType.BuiltIn("json") with { IsArray = true },
        ["tags"] = ColumnType.BuiltIn("text") with { IsArray = true },
        ["prices"] = ColumnType.BuiltIn("money") with { IsArray = true },
        ["spot"] = ColumnType.BuiltIn("point"),
        ["spots"] = ColumnType.BuiltIn("point") with { IsArray = true },
        ["num"] = ColumnType.BuiltIn("numeric"),
        ["flt"] = ColumnType.BuiltIn("float8"),
        ["rank"] = ColumnType.BuiltIn("int4"),
        ["total"] = ColumnType.BuiltIn("int4"),
        ["parts"] = ColumnType.BuiltIn("int4"),
        ["active"] = ColumnType.BuiltIn("bool"),
        ["at"] = ColumnType.BuiltIn("timestamptz"),
        ["reserved_at"] = ColumnType.BuiltIn("timestamptz"),
        ["day"] = ColumnType.BuiltIn("date"),
        ["raw"] = ColumnType.BuiltIn("bytea"),
        ["mood"] = new("public", "mood", TypeKind.Enum),
        ["moods"] = new("public", "mood", TypeKind.Enum, IsArray: true),
        ["pair"] = new("public", "pair", TypeKind.Other),
        ["mail"] = new("public", "citext", TypeKind.Extension),
        ["place"] = new("public", "vector", TypeKind.Extension),
    };

    /// <summary>A database whose tables all have the same columns and no history trigger.</summary>
    internal static DatabaseFacts Facts { get; } = new(
        [Table("public", "users"), Table("public", "people"), Table("app", "users", isVisible: false), Table("app", "Users", isVisible: false)],
        [
            new("public", "citext", true, TypeKind.Extension),
            new("public", "vector", true, TypeKind.Extension),
            new("extensions", "geometry", false, TypeKind.Extension),
            new("public", "mood", true, TypeKind.Enum),
            new("public", "pair", true, TypeKind.Other),
        ],
        [new("pg_catalog", "C", true, true), new("pg_catalog", "default", true, true), Loose],
        [new("public", "vector_cosine_ops", true), new("extensions", "gin_trgm_ops", false)],
        new HashSet<string>(["upper", "public.upper", "risky", "public.risky"], StringComparer.Ordinal),
        new HashSet<string>(StringComparer.Ordinal),
        [],
        []);

    internal static ExistingTable Table(string schema, string name, bool isVisible = true, bool hasHistory = false, bool isPartition = false) =>
        new(schema, name, isVisible, isPartition, hasHistory, Columns);

    /// <summary>Checks one pending migration.</summary>
    internal static IReadOnlyList<MigrationProblem> Sql(string? sql) => Files(sql);

    /// <summary>Checks pending migrations with the names <c>1.sql</c>, <c>2.sql</c> and so on. One with a concurrent index has no transaction.</summary>
    internal static IReadOnlyList<MigrationProblem> Files(params string?[] files) => FilesAfter([], files);

    /// <summary>Checks pending migrations of a database in which the visible table <c>users</c> has the history trigger.</summary>
    internal static IReadOnlyList<MigrationProblem> WithHistory(params string?[] files) =>
        With(Facts with { Tables = [Table("public", "users", hasHistory: true)] }, files);

    internal static IReadOnlyList<MigrationProblem> With(DatabaseFacts facts, params string?[] files) =>
        Find(Describe(files), RunningVersion.None, [], facts);

    /// <summary>Checks pending migrations of which the running version already has some.</summary>
    internal static IReadOnlyList<MigrationProblem> FilesAfter(string[] known, params string?[] files)
    {
        var described = Describe(files);
        return Find(described, Running([.. described.Where(file => known.Contains(file.Name))]), Applied(""));
    }

    /// <summary>Compares described and applied migrations, written as <c>name</c> or <c>name:checksum</c>, with harmless SQL.</summary>
    internal static IReadOnlyList<MigrationProblem> History(string described, string applied, string[]? lines = null, string running = "", string other = "") =>
        MigrationCheck.FindProblems(
            "1.4",
            lines ?? ["1.4"],
            Named(described, "create schema a"),
            Running(Named(running, null)),
            "one",
            new Dictionary<string, IReadOnlyList<AppliedMigration>>(StringComparer.Ordinal) { ["one"] = Applied(applied), ["two"] = Applied(other) },
            Facts);

    internal static IReadOnlyList<MigrationProblem> Find(IReadOnlyList<DescribedMigration> described, RunningVersion running, IReadOnlyList<AppliedMigration> applied, DatabaseFacts? facts = null) =>
        MigrationCheck.FindProblems(
            "1.4",
            ["1.4"],
            described,
            running,
            "one",
            new Dictionary<string, IReadOnlyList<AppliedMigration>>(StringComparer.Ordinal) { ["one"] = applied },
            facts ?? Facts);

    internal static void AssertOne(string reason, params string[] files) =>
        Assert.Contains(reason, Assert.Single(Files(files)).Reason, StringComparison.Ordinal);

    private static RunningVersion Running(DescribedMigration[] migrations) =>
        migrations.Length == 0 ? RunningVersion.None : new RunningVersion(migrations);

    private static DescribedMigration[] Describe(string?[] files) =>
        [.. files.Select(static (sql, index) =>
            new DescribedMigration($"{index + 1}.sql", "same", sql, sql?.Contains("concurrently", StringComparison.Ordinal) ?? false))];

    private static DescribedMigration[] Named(string list, string? sql) =>
        [.. Split(list).Select(item => new DescribedMigration(item.Name, item.Checksum, sql))];

    private static AppliedMigration[] Applied(string list) =>
        [.. Split(list).Select(static item => new AppliedMigration(item.Name, item.Checksum, 1))];

    private static IEnumerable<(string Name, string Checksum)> Split(string list) => list
        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(static item => item.Split(':'))
        .Select(static parts => (parts[0], parts.ElementAtOrDefault(1) ?? "same"));
}
