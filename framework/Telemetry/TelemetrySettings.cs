using OpenTelemetry.Exporter;

namespace Larasharp.Framework.Telemetry;

public sealed class TelemetrySettings
{
    private readonly List<string> sources = [];
    private readonly List<string> meters = [];
    private readonly Dictionary<string, object> resourceAttributes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> headers = new(StringComparer.Ordinal);

    public OtlpExportProtocol Protocol { get; set; } = OtlpExportProtocol.Grpc;
    public string? ServiceVersion { get; set; }
    public IReadOnlyList<string> Sources => sources;
    public IReadOnlyList<string> Meters => meters;
    public IReadOnlyDictionary<string, object> ResourceAttributes => resourceAttributes;
    public IReadOnlyDictionary<string, string> Headers => headers;

    public TelemetrySettings AddSource(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        sources.Add(name.Trim());
        return this;
    }

    public TelemetrySettings AddMeter(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        meters.Add(name.Trim());
        return this;
    }

    public TelemetrySettings AddResourceAttribute(string key, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        resourceAttributes[key.Trim()] = value;
        return this;
    }

    public TelemetrySettings AddHeader(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        if (HasInvalidHeaderCharacters(name, allowEquals: false) || HasInvalidHeaderCharacters(value, allowEquals: true))
            throw new ArgumentException("OTLP headers cannot contain commas, newlines, or '=' in header names.", nameof(name));
        headers[name.Trim()] = value;
        return this;
    }

    internal string? FormatHeaders() =>
        headers.Count == 0
            ? null
            : string.Join(",", headers.Select(entry => $"{entry.Key}={entry.Value}"));

    private static bool HasInvalidHeaderCharacters(string text, bool allowEquals) =>
        text.Contains(',', StringComparison.Ordinal)
        || text.Contains('\r', StringComparison.Ordinal)
        || text.Contains('\n', StringComparison.Ordinal)
        || (!allowEquals && text.Contains('=', StringComparison.Ordinal));
}
