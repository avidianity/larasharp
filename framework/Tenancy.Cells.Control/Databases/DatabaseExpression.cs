using Npgsql;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>
/// A definition, or a part of one, that PostgreSQL keeps as a tree and prints as text. It is a fact of its own.
/// A restore reads the first print, and the tree that it makes can give another print with the same meaning.
/// </summary>
/// <param name="Fact">The name of the fact.</param>
/// <param name="Before">What stands before the text in a statement that PostgreSQL can run.</param>
/// <param name="Text">The printed text.</param>
/// <param name="After">What stands after the text.</param>
/// <param name="Print">The query that prints the text again after the statement.</param>
internal sealed record DatabaseExpression(string Fact, string Before, string Text, string After, string Print)
{
    private static readonly string[] Lists =
    [
        "copy_views", "copy_defaults", "copy_rules", "copy_definitions", "copy_statistics",
        "copy_print_checks", "copy_print_indexes", "copy_print_policies", "copy_print_triggers", "copy_print_partition_keys",
    ];

    internal static async Task<List<DatabaseExpression>> ListAsync(ServerSession inside, CancellationToken cancellationToken)
    {
        var temporary = await DatabaseObject.ListTemporaryAsync(inside, cancellationToken).ConfigureAwait(false);
        List<DatabaseExpression> found = [];
        foreach (var list in Lists)
        {
            found.AddRange((await inside.Sql.ListAsync(
                list,
                static reader => (Id: reader.GetString(0), Expression: new DatabaseExpression(
                    reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5))),
                cancellationToken).ConfigureAwait(false)).Where(row => !temporary.Contains(row.Id)).Select(static row => row.Expression));
        }

        return found;
    }

    /// <summary>
    /// Finds the expressions of the copy that PostgreSQL understands exactly as the ones of the source, although the texts differ.
    /// It reads both texts in the copy, and then prints both again. All of it is rolled back. A text that it cannot read counts as different.
    /// <para>
    /// The texts come from a database that nobody trusts, and the control login may do more than its owner.
    /// So each one can only define something, and nothing that PostgreSQL would run while it reads the text stays.
    /// </para>
    /// </summary>
    internal static async Task<List<DatabaseExpression>> FindEqualAsync(
        List<DatabaseExpression> source, List<DatabaseExpression> copy, ServerSession inside, CancellationToken cancellationToken)
    {
        var texts = source.ToDictionary(static part => part.Fact, static part => part.Text, StringComparer.Ordinal);
        var changed = copy.FindAll(part => texts.TryGetValue(part.Fact, out var text) && text != part.Text);
        List<DatabaseExpression> equal = [];
        if (changed.Count == 0)
            return equal;
        await inside.TryOutAsync(async () =>
        {
            await inside.ExecuteAsync("set local check_function_bodies = off", cancellationToken).ConfigureAwait(false);
            foreach (var statement in await inside.ListAsync("copy_make_room", cancellationToken).ConfigureAwait(false))
                await inside.ExecuteAsync(statement, cancellationToken).ConfigureAwait(false);
            // PostgreSQL refuses a savepoint directly after a domain lost a constraint. A new object changes that.
            await inside.ExecuteAsync("create view pg_temp.larasharp_room as select 1 as value", cancellationToken).ConfigureAwait(false);
            foreach (var part in changed)
            {
                var print = await part.PrintAsync(part.Text, inside, cancellationToken).ConfigureAwait(false);
                if (print is not null && print == await part.PrintAsync(texts[part.Fact], inside, cancellationToken).ConfigureAwait(false))
                    equal.Add(part);
            }
        }, cancellationToken).ConfigureAwait(false);
        return equal;
    }

    private async Task<string?> PrintAsync(string text, ServerSession inside, CancellationToken cancellationToken)
    {
        string? print = null;
        await inside.ExecuteAsync("savepoint print", cancellationToken).ConfigureAwait(false);
        try
        {
            await inside.ExecuteAsync($"{Before}{text}{After}", cancellationToken).ConfigureAwait(false);
            print = await inside.ReadAsync(Print, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (!error.IsTransient)
        {
            // PostgreSQL cannot read this text, so it stays a difference.
        }

        await inside.ExecuteAsync("rollback to savepoint print", cancellationToken).ConfigureAwait(false);
        return print;
    }
}
