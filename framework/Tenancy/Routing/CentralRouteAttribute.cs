namespace Larasharp.Framework.Tenancy.Routing;

/// <summary>Marks an endpoint that runs without a tenant. It answers only on the hosts in <c>TENANCY_CENTRAL_HOSTS</c>.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class CentralRouteAttribute : Attribute;
