using Larasharp.Framework.Database;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>What a PostgreSQL server says about one database.</summary>
/// <param name="Name">The name.</param>
/// <param name="Owner">The login that owns it.</param>
/// <param name="IsOwn">Whether the control tool owns it.</param>
/// <param name="IsOpen">Whether it accepts connections.</param>
/// <param name="IsHalfDropped">Whether its removal was interrupted. PostgreSQL then only accepts another removal.</param>
/// <param name="IsPublic">Whether every login has a right on it.</param>
/// <param name="Visitors">The logins of cells that may connect to it, also through a group.</param>
/// <param name="Creators">The logins of cells that may create schemas in it.</param>
/// <param name="Users">The logins of cells with any right on it.</param>
internal sealed record DatabaseFacts(
    string Name,
    string Owner,
    bool IsOwn,
    bool IsOpen,
    bool IsHalfDropped,
    bool IsPublic,
    IReadOnlyList<string> Visitors,
    IReadOnlyList<string> Creators,
    IReadOnlyList<string> Users)
{
    /// <summary>Reads the databases that exist.</summary>
    internal static Task<List<DatabaseFacts>> ListAsync(
        EmbeddedSql sql, IEnumerable<string> names, IReadOnlySet<string> cellLogins, CancellationToken cancellationToken) => sql.ListAsync(
            "list_databases",
            static reader => new DatabaseFacts(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetBoolean(2),
                reader.GetBoolean(3),
                reader.GetBoolean(4),
                reader.GetBoolean(5),
                reader.Get<string[]>(6),
                reader.Get<string[]>(7),
                reader.Get<string[]>(8)),
            cancellationToken,
            ("names", names.ToArray()),
            ("logins", cellLogins.ToArray()));

    /// <summary>Finds a wrong owner and wrong rights.</summary>
    /// <param name="tenant">The short name of its tenant.</param>
    /// <param name="login">The login of the cell that serves the tenant.</param>
    internal IEnumerable<string> FindProblems(string tenant, string login)
    {
        if (IsHalfDropped)
        {
            yield return $"Somebody began to drop database '{Name}' of tenant '{tenant}', so PostgreSQL does not open it any more. Restore it from a backup.";
            yield break;
        }

        if (!IsOwn)
            yield return $"Database '{Name}' of tenant '{tenant}' belongs to the login '{Owner}'. Only the login of the control tool may own it, because an owner can open a database that a move closed.";
        if (!IsOpen)
            yield return $"Database '{Name}' of tenant '{tenant}' is closed, but no move is running.";
        if (IsPublic)
            yield return $"Every login of the server has rights on database '{Name}' of tenant '{tenant}'. Take them from PUBLIC.";
        if (!Visitors.Contains(login, StringComparer.Ordinal))
            yield return $"The login '{login}' has no right to connect to database '{Name}' of tenant '{tenant}'.";
        if (!Creators.Contains(login, StringComparer.Ordinal))
            yield return $"The login '{login}' has no right to create schemas in database '{Name}' of tenant '{tenant}'.";

        // With a right of PUBLIC, all other logins would follow.
        foreach (var other in Users.Where(user => !IsPublic && user != login && user != Owner))
            yield return $"The login '{other}' of another cell has rights on database '{Name}' of tenant '{tenant}'.";
    }
}
