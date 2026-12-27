using Larasharp.Framework.Configuration;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Http;

internal static class HttpCacheKeys
{
    internal static string Prefix(AppOptions app) => $"http:{app.Environment}:{Hash(app.Name)}:";

    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
