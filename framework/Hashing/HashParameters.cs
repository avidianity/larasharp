namespace Larasharp.Framework.Hashing;

/// <summary>Optional per-call hashing parameter overrides.</summary>
public sealed record HashParameters
{
    public int? Rounds { get; init; }
    public int? Memory { get; init; }
    public int? Time { get; init; }
    public int? Threads { get; init; }
    public bool? Verify { get; init; }
    public int? Limit { get; init; }
}
