using Larasharp.Framework.Tenancy.Databases.Moves;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>One right on one object, or one default right for later objects.</summary>
/// <param name="Kind">The kind of the object, for example <c>table</c> or <c>default tables</c>.</param>
/// <param name="Target">The quoted name of the object, or of the schema of a default right.</param>
/// <param name="Part">The quoted column in parentheses, or an empty text.</param>
/// <param name="Privilege">The name of the right.</param>
/// <param name="IsGrantable">True when the grantee may give the right to others.</param>
/// <param name="Grantee"><c>cell</c>, <c>control</c>, <c>public</c>, or <c>role</c> and a name.</param>
internal sealed record DatabaseGrant(string Kind, string Target, string Part, string Privilege, bool IsGrantable, string Grantee)
{
    internal const string RolePrefix = "role ";
    private const string DefaultPrefix = "default ";

    /// <summary>Gets the name of the grantee, when it is neither a cell nor the control tool nor everybody.</summary>
    internal string? Role => Grantee.StartsWith(RolePrefix, StringComparison.Ordinal) ? Grantee[RolePrefix.Length..] : null;

    internal static async Task<List<DatabaseGrant>> ListAsync(ServerSession inside, string login, CancellationToken cancellationToken) =>
        [.. (await ReadAsync(inside, login, cancellationToken).ConfigureAwait(false)).Select(static found => found.Grant)];

    /// <summary>Reads each right, and the login that gave it when that is not the owner of the object.</summary>
    internal static async Task<List<(DatabaseGrant Grant, string Giver)>> ReadAsync(ServerSession inside, string login, CancellationToken cancellationToken)
    {
        var members = await DatabaseObject.ListHiddenAsync(inside, cancellationToken).ConfigureAwait(false);
        List<(DatabaseGrant Grant, string Giver)> grants = [];
        foreach (var list in (string[])["copy_table_rights", "copy_column_rights", "copy_type_rights", "copy_object_rights"])
            grants.AddRange(await ReadListAsync(inside, list, login, members, cancellationToken).ConfigureAwait(false));
        grants.AddRange((await ListDefaultsAsync(inside, login, cancellationToken).ConfigureAwait(false)).Select(static grant => (grant, "")));
        return grants;
    }

    /// <summary>Brings the default rights of a login back to the ones of a new login. PostgreSQL then forgets the login in this database.</summary>
    internal static async Task ClearDefaultsAsync(ServerSession inside, TenantDatabase copy, CancellationToken cancellationToken)
    {
        var present = await ListDefaultsAsync(inside, copy.Login, cancellationToken).ConfigureAwait(false);
        var first = await ReadListAsync(inside, "copy_default_rights", copy.Login, [], cancellationToken, ("is_first", true)).ConfigureAwait(false);
        await ChangeAsync(inside, present, [.. first.Select(static found => found.Grant)], copy, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes the rights in a copy equal to the ones of the source.
    /// The second round gives back a right on a column, which PostgreSQL removes together with the same right on the table.
    /// </summary>
    internal static async Task ApplyAsync(
        ServerSession inside, IReadOnlyList<DatabaseGrant> wanted, TenantDatabase copy, CancellationToken cancellationToken)
    {
        for (var round = 0; round < 2; round++)
        {
            var present = await ListAsync(inside, copy.Login, cancellationToken).ConfigureAwait(false);
            await ChangeAsync(inside, present, wanted, copy, cancellationToken).ConfigureAwait(false);
        }
    }

    internal string Write(TenantDatabase copy, bool give)
    {
        var grantee = Grantee switch
        {
            "cell" => ServerSession.Quote(copy.Login),
            "control" => ServerSession.Quote(copy.Server.Username),
            "public" => "public",
            _ => ServerSession.Quote(Role!),
        };
        var end = give ? $"to {grantee}{(IsGrantable ? " with grant option" : "")}" : $"from {grantee}";
        var verb = give ? "grant" : "revoke";
        if (!Kind.StartsWith(DefaultPrefix, StringComparison.Ordinal))
            return $"{verb} {Privilege} {Part} on {Kind} {Target} {end}";
        var schema = Target.Length > 0 ? $" in schema {Target}" : "";
        return $"alter default privileges for role {ServerSession.Quote(copy.Login)}{schema} {verb} {Privilege} on {Kind[DefaultPrefix.Length..]} {end}";
    }

    private static async Task ChangeAsync(
        ServerSession inside, IReadOnlyList<DatabaseGrant> present, IReadOnlyList<DatabaseGrant> wanted, TenantDatabase copy, CancellationToken cancellationToken)
    {
        var changes = present.Except(wanted).Select(grant => grant.Write(copy, give: false))
            .Concat(wanted.Except(present).Select(grant => grant.Write(copy, give: true)));
        foreach (var change in changes)
            await inside.ExecuteAsync(change, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<List<DatabaseGrant>> ListDefaultsAsync(ServerSession inside, string login, CancellationToken cancellationToken)
    {
        var everywhere = await ReadListAsync(inside, "copy_default_rights", login, [], cancellationToken, ("is_first", false)).ConfigureAwait(false);
        var inSchemas = await ReadListAsync(inside, "copy_schema_default_rights", login, [], cancellationToken).ConfigureAwait(false);
        return [.. everywhere.Concat(inSchemas).Select(static found => found.Grant)];
    }

    private static async Task<List<(DatabaseGrant Grant, string Giver)>> ReadListAsync(
        ServerSession inside, string list, string login, HashSet<string> members, CancellationToken cancellationToken, params (string, object?)[] parameters)
    {
        var objects = (await inside.Sql.ListAsync(
            list,
            static reader => (
                Id: reader.GetString(0), Kind: reader.GetString(1), Target: reader.GetString(2), Part: reader.GetString(3), Owner: reader.GetString(4), Rights: reader.GetString(5)),
            cancellationToken,
            [("login", login), .. parameters]).ConfigureAwait(false)).FindAll(row => !members.Contains(row.Id));
        return await inside.Sql.ListAsync(
            "copy_grants",
            reader =>
            {
                var (place, giver) = (objects[reader.GetInt32(0)], reader.GetString(4));
                var grantee = NameGrantee(reader.GetString(3), login, inside.Server.Login);
                return (new DatabaseGrant(place.Kind, place.Target, place.Part, reader.GetString(1), reader.GetBoolean(2), grantee), giver == place.Owner ? "" : giver);
            },
            cancellationToken,
            ("rights", objects.Select(static row => row.Rights).ToArray())).ConfigureAwait(false);
    }

    /// <summary>Gives both cell logins one name, so two databases can be compared.</summary>
    private static string NameGrantee(string role, string cell, string control)
    {
        if (role.Length == 0)
            return "public";
        if (role == cell)
            return "cell";
        return role == control ? "control" : RolePrefix + role;
    }
}
