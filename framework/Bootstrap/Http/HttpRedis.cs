using Larasharp.Framework.Configuration;
using StackExchange.Redis;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Bootstrap.Http;

internal sealed record HttpRedis(IDatabase Database, string Prefix)
{
    public static HttpRedis Create(ApplicationOptions config, ConnectionMultiplexer connection) =>
        new(connection.GetDatabase(), $"http:{config.App.Environment}:{Hash(config.App.Name)}:");

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
