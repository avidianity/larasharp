using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Telemetry;

/// <summary>The settings of OpenTelemetry exporting.</summary>
public sealed record TelemetryOptions(bool Enabled, Uri Endpoint) : ISettings<TelemetryOptions>
{
    /// <summary>The default local OTLP collector address.</summary>
    public static readonly Uri DefaultEndpoint = new("http://localhost:4317");

    /// <inheritdoc />
    public static string Section => "telemetry";

    /// <inheritdoc />
    public static TelemetryOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(
            env.Bool("OTEL_ENABLED", defaultValue: false),
            env.Uri("OTEL_EXPORTER_OTLP_ENDPOINT", DefaultEndpoint));
    }

    /// <summary>Checks that the OTLP endpoint is a plain HTTP or HTTPS URL without credentials, query, or fragment.</summary>
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (Endpoint is null)
            throw SettingsError.Missing("OTEL_EXPORTER_OTLP_ENDPOINT");
        if (!Endpoint.IsAbsoluteUri
            || Endpoint.Scheme is not ("http" or "https")
            || Endpoint.UserInfo.Length > 0
            || Endpoint.Query.Length > 0
            || Endpoint.Fragment.Length > 0)
        {
            throw SettingsError.Of(
                "OTEL_EXPORTER_OTLP_ENDPOINT",
                "must be an http or https URL without credentials, query string, or fragment.");
        }
    }
}
