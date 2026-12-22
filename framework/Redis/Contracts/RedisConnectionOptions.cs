namespace Larasharp.Framework.Redis.Contracts;

/// <summary>Connection settings for a named Redis connection.</summary>
public sealed record RedisConnectionOptions(
    string Name,
    string ConnectionString,
    int Database = -1,
    string? KeyPrefix = null)
{
    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(ConnectionString);
        if (Database < -1)
            throw new ArgumentOutOfRangeException(nameof(Database), "Redis database index cannot be less than -1.");
    }
}
