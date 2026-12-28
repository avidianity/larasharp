using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;
using StackExchange.Redis;

namespace Larasharp.Framework.Redis;

/// <summary>The default Redis server and credentials.</summary>
public sealed record RedisOptions(Secret? Connection) : ISettings<RedisOptions>
{
    public static string Section => "redis";

    public static RedisOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.OptionalSecret("REDIS_CONNECTION"));
    }

    internal static ConnectionMultiplexer Connect(string value) => ConnectionMultiplexer.Connect(Parse(value));

    public void RequireConnection()
    {
        if (Connection is null || Connection.IsEmpty)
            throw SettingsError.Missing("REDIS_CONNECTION");
        _ = Parse(Connection.Reveal());
    }

    private static ConfigurationOptions Parse(string value)
    {
        try
        {
            var parsed = ConfigurationOptions.Parse(value);
            if (parsed.EndPoints.Count > 0)
                return parsed;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            // The parser can quote the input in its message.
        }
        throw SettingsError.Of("REDIS_CONNECTION", "must contain a valid server address and connection options.");
    }
}
