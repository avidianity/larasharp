using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Cache;

public sealed record CacheOperation(
    string Scope, string Key, CacheVerb Verb, string Value = "", TimeSpan? Lifetime = null, string? Expected = null)
{
    public const string InvalidCounter = "Cache counter is not an integer.";

    /// <summary>Gets whether the operation targets a lock.</summary>
    public bool IsLock => Scope.StartsWith(CacheStore.LocksScopePrefix, StringComparison.Ordinal);

    public bool IsData => Scope.StartsWith("data:", StringComparison.Ordinal);

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Scope);
        ArgumentNullException.ThrowIfNull(Value);
        if (Verb != CacheVerb.Clear)
            ArgumentException.ThrowIfNullOrWhiteSpace(Key);
        if (!Enum.IsDefined(Verb) || (Verb == CacheVerb.Clear && !IsData))
            throw new ArgumentException("Unknown or disallowed cache operation.", nameof(Verb));
        ValidateArguments();
    }

    private void ValidateArguments()
    {
        if (Verb is CacheVerb.Release or CacheVerb.Replace)
            ArgumentNullException.ThrowIfNull(Expected);
        if (!Lifetime.HasValue && Verb is CacheVerb.Put or CacheVerb.Add or CacheVerb.Replace)
            throw new ArgumentException("A write needs a lifetime.", nameof(Lifetime));
        if (Lifetime is { } ttl)
            CheckLifetime(ttl, nameof(Lifetime));
    }

    /// <summary>Refuses a lifetime that no driver can store.</summary>
    internal static void CheckLifetime(TimeSpan ttl, [CallerArgumentExpression(nameof(ttl))] string? name = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1), name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ttl, TimeSpan.FromDays(36500), name);
    }
}
