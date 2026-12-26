using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Checks a new column of a table that already exists.</summary>
internal static class ColumnCheck
{
    internal static IEnumerable<Refusal> Add(ColumnDef column, string table, CreatedNames created)
    {
        var name = $"{table}.{PgIdentifier.Quote(column.Colname)}";
        var constraints = column.Constraints.Select(static node => node.Constraint).ToList();
        if (constraints.Any(static constraint => constraint.Contype is not (ConstrType.ConstrNull or ConstrType.ConstrNotnull or ConstrType.ConstrDefault)))
        {
            yield return new Refusal(
                $"adds the column {name} with a constraint, a generated value or an identity. This can rewrite or block the table, and the old version may write rows that break it.",
                $"Add a nullable column without it, and let the new version write and check the value. {Refusal.NextLine}");
        }

        if (!ColumnTypes.IsKnown(column.TypeName, created) && !IsPlainExtension(column.TypeName, constraints, created))
        {
            yield return new Refusal(
                $"adds the column {name} with the type {CreatedNames.Show(column.TypeName.Names)}. This type is not built in, so it can hide a domain, a sequence or a check that rewrites and blocks the table.",
                "Use a built-in type, an enum, or a composite type or range of built-in types that a pending migration creates. A type of an extension, such as 'citext', is accepted without 'not null' and default when the database already has the extension.");
        }

        var value = constraints.Find(static constraint => constraint.Contype == ConstrType.ConstrDefault)?.RawExpr;
        if (value is not null && !IsComputedOnce(value, column.TypeName, created))
        {
            yield return new Refusal(
                $"adds the column {name} with a default that is not constant. Such a default can rewrite the whole table and block it.",
                "Use a plain value as the default, or 'now()' for a date or time, or add a nullable column and let the new version write the value.");
        }

        if (constraints.Any(static constraint => constraint.Contype == ConstrType.ConstrNotnull) && (value is null || Constants.IsNull(value)))
        {
            yield return new Refusal(
                $"adds the column {name} with 'not null' but without a default, so the old version cannot insert rows any more.",
                "Allow null, or add a constant default.");
        }
    }

    /// <summary>Whether a column of a type from an extension stays null, so that PostgreSQL runs no code of the extension.</summary>
    private static bool IsPlainExtension(TypeName type, List<Constraint> constraints, CreatedNames created) =>
        created.IsFromExtension(type) && constraints.TrueForAll(static constraint => constraint.Contype == ConstrType.ConstrNull);

    /// <summary>Whether PostgreSQL computes the default once for all existing rows. A cast of your own could run other code. A time in another type could fail later, for example in a short text.</summary>
    private static bool IsComputedOnce(Node value, TypeName type, CreatedNames created) =>
        (Constants.IsConstant(value, created) && (!created.HasOwnCasts || Constants.IsLiteral(value))) || (ColumnTypes.IsMoment(type) && Constants.IsTransactionTime(value));
}
