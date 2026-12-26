using Larasharp.Framework.Tenancy.Databases.Moves;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Finds what a copy of a database would lose or change. Each reason tells the operator what to do.</summary>
internal static class DatabaseRefusals
{
    internal static async Task<List<string>> ListAsync(
        ServerSession inside, TenantDatabase database, bool isBetweenServers, CancellationToken cancellationToken)
    {
        var login = ("login", (object?)database.Login);
        List<string> reasons =
        [
            .. await inside.ListAsync("copy_refused_reads", cancellationToken, login, ("sees_all", inside.Server.SeesAllRows)).ConfigureAwait(false),
            .. await inside.ListAsync("copy_refused_usage", cancellationToken, login).ConfigureAwait(false),
            .. await inside.ListAsync("copy_refused_large_objects", cancellationToken).ConfigureAwait(false),
            .. await inside.ListAsync("copy_refused_programs", cancellationToken).ConfigureAwait(false),
            .. await inside.ListAsync("copy_refused_logins", cancellationToken, login).ConfigureAwait(false),
            .. await inside.ListAsync("copy_refused_indexes", cancellationToken).ConfigureAwait(false),
            .. await FindForeignOwnersAsync(inside, database.Login, cancellationToken).ConfigureAwait(false),
            .. await FindForeignGiversAsync(inside, database.Login, cancellationToken).ConfigureAwait(false),
            .. await FindChangedRightsAsync(inside, cancellationToken).ConfigureAwait(false),
        ];
        if (isBetweenServers)
        {
            reasons.AddRange(await inside.ListAsync("copy_refused_by_dump", cancellationToken).ConfigureAwait(false));
            reasons.AddRange(await inside.ListAsync("copy_refused_schema", cancellationToken, login).ConfigureAwait(false));
        }

        return reasons;
    }

    private static async Task<IEnumerable<string>> FindForeignOwnersAsync(ServerSession inside, string login, CancellationToken cancellationToken)
    {
        var objects = await DatabaseObject.ListAsync(inside, cancellationToken).ConfigureAwait(false);
        return objects.Where(found => found.BelongsToOther(login)).Select(found =>
            $"{found.Title} belongs to the login \"{found.Owner}\". Run: alter {found.Title} owner to {ServerSession.Quote(login)};");
    }

    private static async Task<IEnumerable<string>> FindForeignGiversAsync(ServerSession inside, string login, CancellationToken cancellationToken)
    {
        var grants = await DatabaseGrant.ReadAsync(inside, login, cancellationToken).ConfigureAwait(false);
        return grants.Where(static found => found.Giver.Length > 0).Select(static found =>
            $"{found.Grant.Kind} {found.Grant.Target} has a right that was given by \"{found.Giver}\" instead of by its owner");
    }

    /// <summary>Finds changed rights on the objects of the server and of extensions, which a cell does not own.</summary>
    private static async Task<List<string>> FindChangedRightsAsync(ServerSession inside, CancellationToken cancellationToken)
    {
        const long FirstOwnObject = 16384;
        var members = await DatabaseObject.ListMembersAsync(inside, cancellationToken).ConfigureAwait(false);
        var first = (await inside.Sql.ListAsync(
            "copy_first_rights", static reader => (reader.GetString(0), reader.GetString(1)), cancellationToken).ConfigureAwait(false)).ToHashSet();
        var present = await inside.Sql.ListAsync(
            "copy_rights",
            static reader => (Id: reader.GetString(0), Part: reader.GetInt32(1), Number: reader.GetInt64(2), Name: reader.GetString(3), Rights: reader.GetString(4)),
            cancellationToken).ConfigureAwait(false);
        return
        [
            .. present
                .Where(found => (found.Number < FirstOwnObject || members.Contains(found.Id)) && !first.Contains(($"{found.Id} {found.Part}", found.Rights)))
                .Select(static found => $"the rights of {found.Name} were changed, and only an administrator can repeat that"),
        ];
    }
}
