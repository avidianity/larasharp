using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Http;

/// <summary>Default per-minute HTTP rate limit loaded from <c>RATE_LIMIT_PER_MINUTE</c>.</summary>
public sealed record RateLimitOptions(int? PerMinute) : ISettings<RateLimitOptions>
{
    public static string Section => "rate_limits";

    public static RateLimitOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.OptionalInt("RATE_LIMIT_PER_MINUTE"));
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (PerMinute is null)
            throw SettingsError.Missing("RATE_LIMIT_PER_MINUTE");
        if (PerMinute <= 0)
            throw SettingsError.Of("RATE_LIMIT_PER_MINUTE", "must be a positive whole number.");
    }
}
