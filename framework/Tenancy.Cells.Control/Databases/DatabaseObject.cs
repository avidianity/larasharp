namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>One object in a database, or a part of one.</summary>
/// <param name="Kind">The kind, for example <c>table</c>.</param>
/// <param name="Name">The quoted name.</param>
/// <param name="Owner">The login that owns it, or an empty text when it has no owner of its own.</param>
/// <param name="Definition">Everything that must be equal in a copy.</param>
internal sealed record DatabaseObject(string Kind, string Name, string Owner, string Definition)
{
    private static readonly string[] Lists = ["copy_relations", "copy_routines", "copy_types", "copy_operators", "copy_texts", "copy_schemas"];
    private static readonly string[] PartLists =
    [
        "copy_parents", "copy_sequences", "copy_indexes", "copy_index_columns", "copy_columns", "copy_triggers", "copy_policies", "copy_policy_roles",
        "copy_type_parts", "copy_text_parts", "copy_extensions", "copy_comments", "copy_partition_keys",
    ];

    /// <summary>Gets the statement that changes the owner, without the new owner.</summary>
    internal string Title => $"{(Kind == "statistics object" ? "statistics" : Kind)} {Name}";

    /// <summary>Lists the objects that do not come with an extension.</summary>
    internal static async Task<List<DatabaseObject>> ListAsync(ServerSession inside, CancellationToken cancellationToken)
    {
        var hidden = await ListHiddenAsync(inside, cancellationToken).ConfigureAwait(false);
        List<(string Id, string Owner, string Definition)> found = [];
        foreach (var list in Lists)
        {
            found.AddRange((await inside.Sql.ListAsync(
                list, static reader => (Id: reader.GetString(0), reader.GetString(1), reader.GetString(2)), cancellationToken).ConfigureAwait(false))
                .Where(row => !hidden.Contains(row.Id)));
        }

        var names = await inside.Sql.ListAsync(
            "copy_names",
            static reader => (Kind: reader.GetString(0), Name: reader.GetString(1)),
            cancellationToken,
            ("ids", found.Select(static row => row.Id).ToArray())).ConfigureAwait(false);
        return [.. found.Zip(names, static (row, name) => new DatabaseObject(name.Kind, name.Name, row.Owner, row.Definition))];
    }

    /// <summary>Lists the parts that belong to other objects.</summary>
    /// <param name="inside">A session inside the database.</param>
    /// <param name="hasRequired">True to list the constraints of required columns, which PostgreSQL has since version 18.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    internal static async Task<List<DatabaseObject>> ListPartsAsync(ServerSession inside, bool hasRequired, CancellationToken cancellationToken)
    {
        var temporary = await ListTemporaryAsync(inside, cancellationToken).ConfigureAwait(false);
        var parts = await ReadAsync("copy_constraints", ("has_required", hasRequired)).ConfigureAwait(false);
        foreach (var list in PartLists)
            parts.AddRange(await ReadAsync(list).ConfigureAwait(false));
        return parts;

        async Task<List<DatabaseObject>> ReadAsync(string list, params (string, object?)[] parameters) => [.. (await inside.Sql.ListAsync(
            list,
            static reader => (Id: reader.GetString(0), Part: new DatabaseObject(reader.GetString(1), reader.GetString(2), "", reader.GetString(3))),
            cancellationToken,
            parameters).ConfigureAwait(false)).Where(row => !temporary.Contains(row.Id)).Select(static row => row.Part)];
    }

    /// <summary>Lists the ids of the objects that come with an extension or a range type.</summary>
    internal static async Task<HashSet<string>> ListMembersAsync(ServerSession inside, CancellationToken cancellationToken) =>
        [.. await inside.ListAsync("copy_members", cancellationToken).ConfigureAwait(false)];

    /// <summary>Lists the ids of temporary objects. A crash of the server can leave them behind, and no copy needs them.</summary>
    internal static async Task<HashSet<string>> ListTemporaryAsync(ServerSession inside, CancellationToken cancellationToken) =>
        [.. await inside.ListAsync("copy_temporary", cancellationToken).ConfigureAwait(false)];

    /// <summary>Lists the ids of all objects that the cell did not make for its rows.</summary>
    internal static async Task<HashSet<string>> ListHiddenAsync(ServerSession inside, CancellationToken cancellationToken)
    {
        var hidden = await ListMembersAsync(inside, cancellationToken).ConfigureAwait(false);
        hidden.UnionWith(await ListTemporaryAsync(inside, cancellationToken).ConfigureAwait(false));
        return hidden;
    }

    /// <summary>
    /// Tells if another login than the one of the cell owns the object. An index follows its table, and a composite type its type.
    /// The schema public belongs to the owner of the database.
    /// </summary>
    internal bool BelongsToOther(string login) =>
        Owner.Length > 0 && Owner != login && Kind is not ("index" or "composite type") && Title != "schema public";
}
