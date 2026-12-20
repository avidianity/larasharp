namespace Larasharp.Framework.Http.RateLimiting;

/// <summary>Names the limiter a route uses. A route without this metadata uses <c>api</c>.</summary>
internal sealed record ThrottleMetadata(string Name);
