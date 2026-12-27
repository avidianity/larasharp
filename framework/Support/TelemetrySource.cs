namespace Larasharp.Framework.Support;

/// <summary>
/// Names a source of traces and metrics that a package offers. <c>Larasharp.Telemetry</c> exports every registered name, and an application
/// without that package ignores them.
/// </summary>
/// <param name="Name">
/// The name of the <see cref="System.Diagnostics.ActivitySource"/> and of the <see cref="System.Diagnostics.Metrics.Meter"/>. A <c>*</c> stands
/// for any text, as in <c>Acme.Storage.*</c>.
/// </param>
public sealed record TelemetrySource(string Name);
