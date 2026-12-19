namespace Larasharp.Platform.Cache;

internal sealed record Operation(string Scope, string Key, string Verb, string Value, long Now, long Until);
