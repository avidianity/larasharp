using Larasharp.Framework.Database;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy;

/// <summary>The settings of the control tool. They come from its own environment, or from the file <c>.env</c> in its folder.</summary>
internal sealed record ControlSettings
{
    private readonly Env env;

    private ControlSettings(Env environment, PostgresConnectionOptions central)
    {
        env = environment;
        Central = central;
        Servers = DatabaseServers.Read(env, env.Keys("CONTROL_"), central);
        Tenancy = ReadTenancy(env);
    }

    /// <summary>Gets the login for the central database. It may create logins and databases. SQL on it must name every schema except <c>pg_catalog</c>.</summary>
    internal PostgresConnectionOptions Central { get; }

    /// <summary>Gets the logins for the PostgreSQL servers of the tenant databases.</summary>
    internal DatabaseServers Servers { get; }

    /// <summary>Gets the hostnames that the application reserves. They are empty when the operator does not repeat these settings here.</summary>
    internal TenancyOptions Tenancy { get; }

    internal static ControlSettings Read(string root) =>
        From(SettingsStore.LoadWithEnvironment(Path.Combine(root, ".env")).CreateEnv());

    internal static ControlSettings From(IReadOnlyDictionary<string, string> values) =>
        From(new SettingsStore(values).CreateEnv());

    private static ControlSettings From(Env env) => new(env, ReadCentral(env));

    /// <summary>Finds a secret of one part, such as the password of a login. Never write it to a table or to the output.</summary>
    internal Secret? FindSecret(string name) =>
        env.ExactSecret(name);

    /// <summary>Gets the password that the operator chose for the database login of a cell.</summary>
    /// <exception cref="TenancyException">The setting is missing.</exception>
    internal Secret CellPassword(string cell)
    {
        // The name of a cell has only small letters, digits and '-', so two cells never have the same setting.
        var name = $"CONTROL_CELL_{cell.ToUpperInvariant().Replace('-', '_')}_PASSWORD";
        return FindSecret(name) ?? throw new TenancyException($"The password for the database login of cell '{cell}' is missing. Set {name}.");
    }

    private static TenancyOptions ReadTenancy(Env env)
    {
        try
        {
            return TenancyOptions.Read(env).Validated();
        }
        catch (InvalidDataException error)
        {
            throw new TenancyException(SettingsError.Describe(error, "is wrong."), error);
        }
        catch (InvalidOperationException error)
        {
            throw new TenancyException(error.Message, error);
        }
    }

    private static PostgresConnectionOptions ReadCentral(Env env)
    {
        var hasDatabaseSettings = env.Keys("DB_").Any();
        if (!hasDatabaseSettings)
            throw new TenancyException("The control tool needs the central database. Set DB_HOST, DB_PORT, DB_DATABASE, DB_USERNAME and DB_PASSWORD.");

        PostgresConnectionOptions central;
        try
        {
            var database = DatabaseOptions.Read(env);
            if (database.Driver is not (null or ControlSql.Driver))
                throw new TenancyException("Cells need PostgreSQL. Set DB_CONNECTION=pgsql.");
            central = PostgresSettings.Read(env).ToConnectionOptions("control");
        }
        catch (InvalidDataException error)
        {
            throw new TenancyException($"{SettingsError.Describe(error, "is missing or wrong.")} Set it in the environment or in the file '.env' of the control tool.", error);
        }

        // Every connection of the control tool comes from these options, also those of DatabaseServers. A login that may create in 'public' could
        // plant a function there that PostgreSQL prefers to its own one, and the control login would run it. So only the schema of the system counts.
        return central with
        {
            ReadHosts = [],
            SearchPath = "pg_catalog",

            // It tells the connections of the tool apart from those of an application with the same login.
            ApplicationName = "larasharp-control-reader",
        };
    }
}
