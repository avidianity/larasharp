namespace Larasharp.Framework.Cache;

public sealed record CacheEntry(string Value, TimeSpan Remaining);
