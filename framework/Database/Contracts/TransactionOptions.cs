using System.Data;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>Controls transaction isolation and retry behavior for transient database failures.</summary>
public sealed record TransactionOptions(
    IsolationLevel? IsolationLevel = null,
    int Attempts = 1,
    TimeSpan? RetryDelay = null,
    TimeProvider? Time = null)
{
    public static TransactionOptions Default { get; } = new();

    internal void Validate()
    {
        if (Attempts < 1)
            throw new ArgumentOutOfRangeException(nameof(Attempts), "Attempts must be at least 1.");
        if (RetryDelay is { } delay && delay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(RetryDelay), "Retry delay cannot be negative.");
    }
}
