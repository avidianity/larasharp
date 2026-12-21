namespace Larasharp.Framework.Http.RateLimiting;

/// <summary>Disables rate limiting on the decorated controller or action.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class DisableThrottleAttribute : Attribute;
