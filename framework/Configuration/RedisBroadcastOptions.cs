namespace Larasharp.Framework.Configuration;

/// <summary>Redis pub/sub broadcasting connection and prefix settings.</summary>
public sealed record RedisBroadcastOptions(string Connection = "default", string Prefix = "");
