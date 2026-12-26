using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy;

/// <summary>The settings of the control tool. They come from its own environment, or from the file <c>.env</c> in its folder.</summary>
internal sealed class ControlSettings
{
    private readonly IReadOnlyDictionary<string, string> values;

    private ControlSettings(IReadOnlyDictionary<string, string> values, DatabaseConnectionOptions central)
    {
        this.values = values;
        Central = central;
        Servers = DatabaseServers.Read(values, central);
        Tenancy = ReadTenancy(values);
    }

    /// <summary>Gets the login for the central database. It may create logins and databases. SQL on it must name every schema except <c>pg_catalog</c>.</summary>
    internal DatabaseConnectionOptions Central { get; }

    /// <summary>Gets the logins for the PostgreSQL servers of the tenant databases.</summary>
    internal DatabaseServers Servers { get; }

    /// <summary>Gets the hostnames that the application reserves. They are empty when the operator does not repeat these settings here.</summary>
    internal TenancyOptions Tenancy { get; }

    internal static ControlSettings Read(string root)
    {
        var path = Path.Combine(root, ".env");
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        if (File.Exists(path))
        {
            FileProtection.Check(path);
            values = new(ApplicationOptions.ReadFileRaw(path), StringComparer.Ordinal);
        }

        foreach (var (name, value) in ApplicationOptions.ReadProcessEnvironment())
            values[name] = value;
        return From(values);
    }

    internal static ControlSettings From(IReadOnlyDictionary<string, string> values) => new(values, ReadCentral(values));

    /// <summary>Finds a secret of one part, such as the password of a login. Never write it to a table or to the output.</summary>
    internal Secret? FindSecret(string name) =>
        values.TryGetValue(name, out var value) && value.Length > 0 ? new Secret(value) : null;

    /// <summary>Gets the password that the operator chose for the database login of a cell.</summary>
    /// <exception cref="TenancyException">The setting is missing.</exception>
    internal Secret CellPassword(string cell)
    {
        // The name of a cell has only small letters, digits and '-', so two cells never have the same setting.
        var name = $"CONTROL_CELL_{cell.ToUpperInvariant().Replace('-', '_')}_PASSWORD";
        return FindSecret(name) ?? throw new TenancyException($"The password for the database login of cell '{cell}' is missing. Set {name}.");
    }

    private static TenancyOptions ReadTenancy(IReadOnlyDictionary<string, string> values)
    {
        try
        {
            return TenancyOptionsLoader.From(values).Validated();
        }
        catch (InvalidDataException error)
        {
            throw new TenancyException($"The setting {error.Message} is wrong.", error);
        }
        catch (InvalidOperationException error)
        {
            throw new TenancyException(error.Message, error);
        }
    }

    private static DatabaseConnectionOptions ReadCentral(IReadOnlyDictionary<string, string> values)
    {
        DatabaseOptions database;
        try
        {
            database = DatabaseEnvironmentReader.Read(new EnvironmentValues(new Dictionary<string, string>(values, StringComparer.Ordinal)), basePath: null);
        }
        catch (InvalidDataException error)
        {
            throw new TenancyException($"The setting {error.Message} is missing or wrong. Set it in the environment or in the file '.env' of the control tool.", error);
        }

        if (database.Driver != ControlSql.Driver)
            throw new TenancyException("Cells need PostgreSQL. Set DB_CONNECTION=pgsql.");
        if (database.Host.Length == 0)
            throw new TenancyException("The control tool needs the central database. Set DB_HOST, DB_PORT, DB_DATABASE, DB_USERNAME and DB_PASSWORD.");

        // Every connection of the control tool comes from these options, also those of DatabaseServers. A login that may create in 'public' could
        // plant a function there that PostgreSQL prefers to its own one, and the control login would run it. So only the schema of the system counts.
        return DatabaseConnectionOptions.FromOptions(database, "control") with
        {
            ReadHosts = [],
            SearchPath = "pg_catalog",

            // It tells the connections of the tool apart from those of an application with the same login.
            ApplicationName = "larasharp-control-reader",
        };
    }
}
