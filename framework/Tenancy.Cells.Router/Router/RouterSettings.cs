using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Net;

namespace Larasharp.Framework.Tenancy.Router;

/// <summary>The settings of the router. They have the same names as in the application, when both need them.</summary>
/// <param name="Central">The login for the central database.</param>
/// <param name="Tenancy">The hosts and the header that can name a tenant.</param>
/// <param name="FileOrigin">The start of every file link, or null when no host is shared.</param>
/// <param name="Proxies">The networks of the TLS proxies, whose <c>X-Forwarded-*</c> headers are true.</param>
/// <param name="StopDelay">How long a router that stops still accepts requests while its readiness route already fails.</param>
/// <param name="StopLimit">How long the open requests may then take.</param>
internal sealed record RouterSettings(
    PostgresConnectionOptions Central, TenancyOptions Tenancy, Uri? FileOrigin, IReadOnlyList<IPNetwork> Proxies, TimeSpan StopDelay, TimeSpan StopLimit)
{
    private const int MaxSeconds = 3600;

    internal static RouterSettings Read(string root)
    {
        var path = Path.Combine(root, ".env");
        var values = ApplicationOptions.ReadProcessEnvironment();
        if (!File.Exists(path))
            return From(values);
        FileProtection.Check(path);
        foreach (var (name, value) in ApplicationOptions.ReadFileRaw(path))
            values.TryAdd(name, value);
        return From(values);
    }

    internal static RouterSettings From(IReadOnlyDictionary<string, string> values)
    {
        try
        {
            var env = new Env(values);
            var tenancy = TenancyOptions.Read(env).Validated();
            return new RouterSettings(
                ReadCentral(values, env),
                tenancy,
                tenancy.SharedHosts.Count > 0 ? ReadFileOrigin(env) : null,
                [.. env.List("ROUTER_TLS_PROXIES").Select(ReadNetwork)],
                ReadSeconds(env, "ROUTER_STOP_DELAY_SECONDS", 5),
                ReadSeconds(env, "ROUTER_STOP_LIMIT_SECONDS", 30));
        }
        catch (InvalidDataException error)
        {
            throw new TenancyException($"{SettingsError.Describe(error, "is missing or wrong.")} Set it in the environment or in the file '.env' of the router.", error);
        }
    }

    private static PostgresConnectionOptions ReadCentral(IReadOnlyDictionary<string, string> values, Env env)
    {
        if (!values.Keys.Any(static key => key.StartsWith("DB_", StringComparison.Ordinal)))
            throw new TenancyException("The router needs the central database. Set DB_HOST, DB_PORT, DB_DATABASE, DB_USERNAME and DB_PASSWORD.");
        var database = DatabaseOptions.Read(env);
        if (database.Driver is not (null or CellsSql.Driver))
            throw new TenancyException("Cells need PostgreSQL. Set DB_CONNECTION=pgsql.");
        return PostgresSettings.Read(env).ToConnectionOptions("default");
    }

    /// <summary>Accepts only what the application accepts, because both compare a link with it.</summary>
    private static Uri ReadFileOrigin(Env env) => StorageOptions.RequireOrigin(env.OptionalUri("FILESYSTEM_URL"));

    /// <summary>Reads a network such as <c>10.0.0.0/24</c>, or one address.</summary>
    private static IPNetwork ReadNetwork(string value)
    {
        if (IPNetwork.TryParse(value, out var network))
            return network;
        return IPAddress.TryParse(value, out var address)
            ? new IPNetwork(address, address.GetAddressBytes().Length * 8)
            : throw new InvalidDataException("ROUTER_TLS_PROXIES");
    }

    private static TimeSpan ReadSeconds(Env env, string name, int fallback) => env.Int(name, fallback) is >= 0 and <= MaxSeconds and var seconds
        ? TimeSpan.FromSeconds(seconds)
        : throw new InvalidDataException(name);
}
