namespace Larasharp.Framework.Tenancy.Routing;

/// <summary>Marks mapped endpoints that run without a tenant.</summary>
public static class TenancyRouteExtensions
{
    /// <summary>Runs the endpoint without a tenant, on the hosts in <c>TENANCY_CENTRAL_HOSTS</c> only.</summary>
    public static TBuilder CentralRoute<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new CentralRouteAttribute());

    /// <summary>Runs the endpoint without a tenant on every host. Use it for health checks only.</summary>
    public static TBuilder HealthRoute<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new HealthRouteAttribute());
}
