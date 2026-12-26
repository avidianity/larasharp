using Google.Protobuf.Collections;
using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// Compares a type, function or operator with a list of built-in names.
/// For a type without a schema, PostgreSQL finds the built-in one first.
/// For a function or operator with arguments, one of your own wins when its argument types fit better, for example <c>lower(varchar)</c>.
/// So also ask <see cref="CreatedNames"/> whether the database has one of its own.
/// </summary>
internal static class BuiltInNames
{
    /// <summary>Reads a list of names that are separated by spaces.</summary>
    internal static FrozenSet<string> List(string names) => names.Split(' ').ToFrozenSet(StringComparer.Ordinal);

    internal static bool IsIn(RepeatedField<Node> name, FrozenSet<string> builtIn) =>
        (name.Count == 1 || HasCatalog(name)) && builtIn.Contains(name[^1].String.Sval);

    private static bool HasCatalog(RepeatedField<Node> name) => name.Count == 2 && name[0].String.Sval == "pg_catalog";
}
