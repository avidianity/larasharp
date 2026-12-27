using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy;

/// <summary>
/// The logins of the control tool for each PostgreSQL server, one setting <c>CONTROL_SERVER_{NAME}</c> for each server.
/// The central database knows only the host and port of a server, and never a login.
/// </summary>
internal sealed class DatabaseServers
{
    private const string Prefix = "CONTROL_SERVER_";
    private const string Example = "postgresql://user:password@host:5432";
    private readonly PostgresConnectionOptions central;
    private readonly Dictionary<string, PostgresConnectionOptions> servers = new(StringComparer.OrdinalIgnoreCase);

    private DatabaseServers(PostgresConnectionOptions central) => this.central = central;

    internal static DatabaseServers Read(Env env, IEnumerable<string> names, PostgresConnectionOptions central)
    {
        var result = new DatabaseServers(central);
        foreach (var name in names.Where(static key => key.StartsWith(Prefix, StringComparison.Ordinal)))
        {
            var server = Parse(name, env.ExactSecret(name)?.Reveal() ?? string.Empty, central);
            if (!result.servers.TryAdd(AddressOf(server), server))
                throw new TenancyException($"Two settings {Prefix}* name the server '{AddressOf(server)}'. Remove one of them.");
        }

        return result;
    }

    /// <summary>Gets the login of the control tool for a database.</summary>
    /// <param name="server">The host and port, as in <c>framework.cells.database_server</c>. Null means the server of the central database.</param>
    /// <param name="database">The database to open.</param>
    /// <exception cref="TenancyException">The control tool has no login for the server.</exception>
    internal PostgresConnectionOptions Open(string? server, string database = "postgres")
    {
        if (server is null)
            return central with { Database = database };
        if (servers.TryGetValue(server, out var found))
            return found with { Database = database };
        return string.Equals(server, AddressOf(central), StringComparison.OrdinalIgnoreCase)
            ? central with { Database = database }
            : throw new TenancyException($"The control tool has no login for the PostgreSQL server '{server}'. Set {Prefix}<NAME>={Example} for it.");
    }

    private static string AddressOf(PostgresConnectionOptions server) => $"{server.Host}:{server.Port}";

    /// <summary>Reads one address. A failure names only the setting, because its value contains a password.</summary>
    private static PostgresConnectionOptions Parse(string name, string value, PostgresConnectionOptions central)
    {
        var isAddress = Uri.TryCreate(value, UriKind.Absolute, out var address)
            && address is { Scheme: "postgresql" or "postgres", Port: > 0, AbsolutePath: "" or "/", Query: "", Fragment: "" };
        var login = isAddress ? address!.UserInfo.Split(':') : [];
        if (login is not [{ Length: > 0 } user, { Length: > 0 } password])
        {
            throw new TenancyException(
                $"The setting {name} must have the form {Example}. Write special characters of the password as in a URL, for example %40 for @.");
        }

        return central with
        {
            Name = name,
            Host = address!.IdnHost,
            Port = address.Port,
            Username = Uri.UnescapeDataString(user),
            Password = new Secret(Uri.UnescapeDataString(password)),
        };
    }
}
