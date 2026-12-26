using Larasharp.Framework.Tenancy.Databases.Moves;
using System.Data;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Everything that must be equal in both databases.</summary>
/// <param name="Facts">Names, which are safe to show, and texts, which are not.</param>
/// <param name="Expressions">The facts that a restore can print in another way.</param>
internal sealed record DatabaseContents(Dictionary<string, string> Facts, List<DatabaseExpression> Expressions)
{
    /// <summary>Reads one database at one point in time.</summary>
    /// <param name="server">A session outside the database.</param>
    /// <param name="inside">A session inside the database.</param>
    /// <param name="database">The database.</param>
    /// <param name="hasRequired">True when both servers keep a constraint for each required column.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    internal static async Task<DatabaseContents> ReadAsync(
        ServerSession server, ServerSession inside, TenantDatabase database, bool hasRequired, CancellationToken cancellationToken)
    {
        Dictionary<string, string> facts = new(StringComparer.Ordinal);
        List<DatabaseExpression> expressions = [];
        var state = await DatabaseState.GetAsync(server, database, cancellationToken).ConfigureAwait(false);
        facts.Add("the encoding or the sort order", state.Locale);
        facts.Add("the comment of the database", state.Mark.Text);
        facts.Add("the connection limit", $"{state.ConnectionLimit}");
        facts.Add("the rights of the login on the database", state.Rights);
        foreach (var setting in await DatabaseSetting.ListAsync(server, database, cancellationToken).ConfigureAwait(false))
            facts.Add($"the setting {setting.Name}{(setting.IsOfCell ? " of the login" : "")}", setting.Value);
        await inside.TransactionAsync(async () =>
        {
            await inside.ExecuteAsync("set transaction read only", cancellationToken).ConfigureAwait(false);
            var objects = await DatabaseObject.ListAsync(inside, cancellationToken).ConfigureAwait(false);
            foreach (var found in objects.Concat(await DatabaseObject.ListPartsAsync(inside, hasRequired, cancellationToken).ConfigureAwait(false)))
                facts.Add($"{found.Kind} {found.Name}", $"{(found.Owner == database.Login ? "cell" : found.Owner)} {found.Definition}");
            foreach (var grant in await DatabaseGrant.ListAsync(inside, database.Login, cancellationToken).ConfigureAwait(false))
                facts.Add($"the right {grant.Privilege} {grant.Part} on {grant.Kind} {grant.Target} of {grant.Grantee}", $"{grant.IsGrantable}");
            expressions = await DatabaseExpression.ListAsync(inside, cancellationToken).ConfigureAwait(false);
            foreach (var expression in expressions)
                facts.Add(expression.Fact, expression.Text);
            var temporary = await DatabaseObject.ListTemporaryAsync(inside, cancellationToken).ConfigureAwait(false);
            foreach (var (id, name, statement) in await inside.Sql.ListAsync(
                "copy_contents", static reader => (reader.GetString(0), reader.GetString(1), reader.GetString(2)), cancellationToken).ConfigureAwait(false))
            {
                if (!temporary.Contains(id))
                    facts.Add(name, await inside.ReadAsync(statement, cancellationToken).ConfigureAwait(false));
            }

            facts.Add("the content of the large objects", (await inside.Sql.ListAsync(
                "copy_large_objects", static reader => $"{reader.GetValue(0)}/{reader.GetValue(1)}/{reader.GetValue(2)}", cancellationToken).ConfigureAwait(false)).Single());
        }, IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        return new DatabaseContents(facts, expressions);
    }

    /// <summary>Gives a fact of the source the text of the copy, when PostgreSQL understands both texts in the same way.</summary>
    internal static async Task AcceptPrintsAsync(DatabaseContents before, DatabaseContents after, ServerSession copy, CancellationToken cancellationToken)
    {
        foreach (var part in await DatabaseExpression.FindEqualAsync(before.Expressions, after.Expressions, copy, cancellationToken).ConfigureAwait(false))
            before.Facts[part.Fact] = part.Text;
    }
}
