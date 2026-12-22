using System.Collections.ObjectModel;

namespace Larasharp.Framework.Hashing;

/// <summary>Parsed algorithm metadata extracted from an encoded password hash.</summary>
public sealed record HashInfo(
    string? Algorithm,
    string AlgorithmName,
    IReadOnlyDictionary<string, int> Options)
{
    public static HashInfo Unknown { get; } = new(null, "unknown", ReadOnlyDictionary<string, int>.Empty);

    public bool IsKnown => Algorithm is not null;
}
