namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>
/// A table of the framework in a tenant database that decides whether somebody has access.
/// A way back brings its revocations to the old database, so nothing that was revoked or used there becomes valid again.
/// The files <c>copy_read_*</c> and <c>copy_write_*</c> belong to it, and all of them have the same form: an id as text, and a time.
/// </summary>
/// <param name="Name">The table with its schema.</param>
/// <param name="Files">The end of the names of its two files.</param>
/// <param name="Columns">The columns that the files use.</param>
internal sealed record AccessTable(string Name, string Files, string[] Columns)
{
    /// <summary>The only list of these tables. A test compares it with the tables of the other packages, because this package does not know them.</summary>
    internal static readonly AccessTable[] All =
    [
        new("framework.revoked_tokens", "tokens", ["token_id", "expires_at"]) { NeedsTable = true },
        new("framework.oauth_clients", "clients",
            ["id", "name", "redirect_uris", "grant_types", "first_party", "is_dynamic", "created_at", "last_used_at", "revoked_at"]) { NeedsTable = true },
        new("framework.oauth_grants", "grants", ["id", "revoked_at"]) { HasForeignKeys = true },
        new("framework.oauth_codes", "codes", ["hash", "used_at"]) { HasForeignKeys = true },
        new("framework.oauth_refresh_tokens", "refresh_tokens", ["hash", "used_at"]) { HasForeignKeys = true },
        new("framework.oauth_requests", "requests", ["id_hash", "expires_at"]) { KeepsOnlyRead = true },
        new("framework.oauth_consents", "consents", ["user_id", "client_id", "resource", "scope", "granted_at"]) { KeepsOnlyRead = true },
    ];

    /// <summary>Its rows revoke access by themselves. The rows of the other tables give access, so without the table nobody has it.</summary>
    internal bool NeedsTable { get; private init; }

    /// <summary>A foreign key of the framework belongs to it. The tool never writes its columns, so PostgreSQL does not run the key.</summary>
    internal bool HasForeignKeys { get; private init; }

    /// <summary>A deleted row ends the access, so the old database keeps only the rows that the new one still has.</summary>
    internal bool KeepsOnlyRead { get; private init; }
}
