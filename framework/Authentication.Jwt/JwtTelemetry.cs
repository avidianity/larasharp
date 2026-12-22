using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Authentication;

/// <summary>Zero-dependency OpenTelemetry-compatible tracing and metrics for JWT operations.</summary>
public static class JwtTelemetry
{
    public const string SourceName = "Larasharp.Authentication.Jwt";

    private static readonly ActivitySource SpanSource = new(SourceName);

    internal static Activity? StartValidation(string algorithm)
    {
        var span = SpanSource.StartActivity("jwt.validate", ActivityKind.Internal);
        span?.SetTag("jwt.algorithm", algorithm);
        return span;
    }

    private static readonly Meter TokenMeter = new(SourceName);
    private static readonly Counter<long> Created = NewCounter("jwt.tokens.created", "Signed JWTs created.");
    private static readonly Counter<long> Validated = NewCounter("jwt.tokens.validated", "JWTs verified.");
    private static readonly Counter<long> Rejected = NewCounter("jwt.tokens.rejected", "JWTs rejected.");

    internal static void RecordCreated(string algorithm, string tokenType) =>
        Created.Add(1,
            new KeyValuePair<string, object?>("jwt.algorithm", algorithm),
            new KeyValuePair<string, object?>("jwt.token_type", tokenType));

    internal static void RecordValidated(string algorithm) =>
        Validated.Add(1, new KeyValuePair<string, object?>("jwt.algorithm", algorithm));

    internal static void RecordRejected(string algorithm, string reason) =>
        Rejected.Add(1,
            new KeyValuePair<string, object?>("jwt.algorithm", algorithm),
            new KeyValuePair<string, object?>("jwt.reason", reason));

    private static Counter<long> NewCounter(string name, string description) =>
        TokenMeter.CreateCounter<long>(name, unit: "{token}", description: description);
}
