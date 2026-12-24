namespace Larasharp.Framework.Tenancy.Routing;

/// <summary>Marks an endpoint that runs without a tenant on every host, also on unknown ones. Use it for health checks only.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class HealthRouteAttribute : Attribute;
