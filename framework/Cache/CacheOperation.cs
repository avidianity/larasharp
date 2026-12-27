namespace Larasharp.Framework.Cache;

public sealed record CacheOperation(
    string Scope, string Key, CacheVerb Verb, string Value = "", TimeSpan? Lifetime = null, string? Expected = null)
{
    public const string InvalidCounter = "Cache counter is not an integer.";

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
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(ttl, TimeSpan.FromDays(36500));
        }
    }
}
