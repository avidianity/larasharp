using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Testing.Runner.Sharding;

internal sealed record ShardUnit(
    string Key,
    string? CollectionName,
    IReadOnlyList<string> ClassNames,
    int TestCaseCount,
    long WeightMs,
    string SortHash)
{
    internal static string ComputeDeterministicHash(string key)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexStringLower(bytes);
    }
}
