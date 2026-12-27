namespace Larasharp.Framework.Cache;

public static class CacheVerbExtensions
{
    public static string Label(this CacheVerb verb) => verb switch
    {
        CacheVerb.Get => "get",
        CacheVerb.Put => "put",
        CacheVerb.Add => "add",
        CacheVerb.Increment => "increment",
        CacheVerb.Replace => "replace",
        CacheVerb.Forget => "forget",
        CacheVerb.Release => "release",
        CacheVerb.Clear => "clear",
        _ => throw new ArgumentOutOfRangeException(nameof(verb)),
    };
}
