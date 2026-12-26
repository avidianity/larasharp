using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Checks a new index.</summary>
internal static class IndexCheck
{
    private const string OwnMigration = "Put it alone in a migration with the line '-- +migrate NoTransaction'.";

    private const string Recover =
        "When the build fails, PostgreSQL keeps an invalid index: drop the invalid index with 'drop index concurrently', and run the migration again.";

    private const string Released =
        "If the file is already released, do not change it. When this is the only problem, check that no index with this name exists, and run the command 'migrate' of the new version by hand before the deploy.";

    internal static IEnumerable<Refusal> Create(IndexStmt index, bool isAlone, bool noTransaction, CreatedNames created)
    {
        var refusals = index.Concurrent ? CheckConcurrent(index, isAlone, noTransaction) : [];
        if (index.IfNotExists)
        {
            refusals = refusals.Append(new Refusal(
                "creates an index with 'if not exists'. This also accepts another index with the same name, or an invalid one that a failed build left behind.",
                $"Leave out 'if not exists'. {Recover} {Released}"));
        }

        if (!created.IsSure(index.Relation))
            return refusals.Append(new Refusal($"creates an index on {CreatedNames.Show(index.Relation)}, but {Refusal.UnknownTable}", Refusal.NameTable));
        if (created.FindTable(index.Relation) is not { } table)
            return refusals.Concat(CheckExisting(index, created));
        table.AddIndex(index);
        return refusals;
    }

    private static IEnumerable<Refusal> CheckConcurrent(IndexStmt index, bool isAlone, bool noTransaction)
    {
        if (!isAlone)
        {
            yield return new Refusal(
                "creates an index with 'concurrently' next to other statements. PostgreSQL runs the statements of a migration in one transaction, and refuses this index there.",
                $"{OwnMigration} An index on a new table needs no 'concurrently'.");
        }
        else if (!noTransaction)
        {
            yield return new Refusal(
                "creates an index with 'concurrently' in a migration that uses a transaction. PostgreSQL refuses this index there.",
                OwnMigration);
        }

        if (index.Idxname.Length == 0)
        {
            yield return new Refusal(
                "creates an index with 'concurrently' without a name. When the build fails, the next run creates a second index, and the invalid first one stays and slows down every write.",
                $"Give the index a name. {Recover}");
        }
    }

    private static IEnumerable<Refusal> CheckExisting(IndexStmt index, CreatedNames created)
    {
        var table = CreatedNames.Show(index.Relation);
        if (index.Unique)
        {
            yield return new Refusal(
                $"adds a unique index to {table}, which already exists, and the old version may write rows that break it.",
                $"Create a normal index, and check the rule in the code of the new version. {Refusal.NextLine}");
        }

        if (!index.Concurrent)
        {
            yield return new Refusal(
                $"creates an index on {table}, which already exists, and blocks its writes until the index is complete.",
                "Use 'create index concurrently', alone in a migration with '-- +migrate NoTransaction'.");
        }

        if (created.HasOwnClasses)
        {
            yield return new Refusal(
                $"creates an index on {table} in a database with a default operator class of its own. PostgreSQL can compare the values with its code, and the check cannot know whether this code fails.",
                "Create the index in a later deploy when no old version runs, or remove the operator class by hand first when nothing uses it.");
        }

        foreach (var refusal in CheckExpressions(index, created))
            yield return refusal;
    }

    private static IEnumerable<Refusal> CheckExpressions(IndexStmt index, CreatedNames created)
    {
        var table = CreatedNames.Show(index.Relation);
        var expressions = new IndexExpressions(index.Relation, created);
        if (expressions.LookIntoOther(index))
        {
            yield return new Refusal(
                $"creates an index on {table} that looks into a column that is not surely of the type 'jsonb'. In a column of the type 'json', this fails for a value with '\\u0000', and then the old version could not write this row.",
                "Add a column of the type 'jsonb' or 'text', let the new version write it, and create the index on that column.");
        }
        else if (index.Descendants<FuncCall>().Any(static call => call.Funcname[^1].String.Sval == "to_tsvector"))
        {
            yield return new Refusal(
                $"creates an index on {table} with 'to_tsvector', which fails for a long text, and then the old version could not write this row.",
                "Add a nullable column of the type 'tsvector', let the new version write it, and create the index on that column. Fill it for old rows in a job.");
        }
        else if (!expressions.HaveKnownColumns(index))
        {
            yield return new Refusal(
                $"creates an index on {table} with a column that is not known, or whose type has no sure order, for example an array of 'json' or a composite type. PostgreSQL can fail when it compares such a value, and then the old version could not write this row.",
                "Use columns of built-in types, enums, or 'citext', 'hstore' and 'ltree', and arrays of them. Or add a column of such a type, let the new version write it, and create the index on that column.");
        }
        else if (!expressions.AreSafe(index))
        {
            yield return new Refusal(
                $"creates an index on {table} with an expression that can fail for a row, and then the old version could not write this row.",
                "Use columns, 'lower', 'upper', 'trim' and 'length' of a text column, 'coalesce' with one column, and operators that compare one column with plain values. " +
                "Do not cast a column, do not compare two columns, and do not mix a date with a 'timestamp' in 'coalesce'. " +
                "Use 'like' only on a text column, with a pattern that is a text literal without a cast and does not end with the escape character. " +
                "When the database has a function of its own with the name of a built-in one, write the schema 'pg_catalog' in front of the name. " +
                "An operator, cast or operator class of its own is not accepted.");
        }
    }
}
