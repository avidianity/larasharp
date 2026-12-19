namespace Larasharp.Framework.Cache;

public sealed record CacheOperation(string Scope, string Key, string Verb, string Value, long Now, long Until);
