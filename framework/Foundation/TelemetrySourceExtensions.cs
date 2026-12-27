using Larasharp.Framework.Support;

namespace Larasharp.Framework.Foundation;

/// <summary>Registers the sources of traces and metrics of a package.</summary>
public static class TelemetrySourceExtensions
{
    /// <summary>Offers a source to <c>Larasharp.Telemetry</c>. The same name counts once, however often a provider registers it.</summary>
    /// <param name="services">The services of the application.</param>
    /// <param name="name">The name of the source and of the meter, where a <c>*</c> stands for any text.</param>
    /// <returns>The same services.</returns>
    public static IServiceCollection AddTelemetrySource(this IServiceCollection services, string name)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var source = new TelemetrySource(name);
        if (!services.Any(service => !service.IsKeyedService && source.Equals(service.ImplementationInstance)))
            services.AddSingleton(source);
        return services;
    }
}
