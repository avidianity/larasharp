using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Encryption;

/// <summary>Zero-dependency OpenTelemetry-compatible tracing and metrics for encryption.</summary>
public static class EncryptionTelemetry
{
    public const string SourceName = "Larasharp.Encryption";

    private static readonly ActivitySource Source = new(SourceName);

    internal static Activity? StartOperation(string operation, string cipher)
    {
        var activity = Source.StartActivity($"encryption.{operation}", ActivityKind.Internal);
        activity?.SetTag("encryption.operation", operation);
        activity?.SetTag("encryption.cipher", cipher);
        return activity;
    }

    private static readonly Meter Meter = new(SourceName);
    private static readonly Counter<long> Operations = Meter.CreateCounter<long>(
        "encryption.operations",
        unit: "{operation}",
        description: "Completed encryption and decryption operations.");
    private static readonly Counter<long> Errors = Meter.CreateCounter<long>(
        "encryption.errors",
        unit: "{error}",
        description: "Failed encryption and decryption operations.");

    internal static void RecordOperation(string operation, string cipher) =>
        Operations.Add(1, CreateTags(operation, cipher));

    internal static void RecordError(Activity? activity, string operation, string cipher, Exception error)
    {
        var tags = CreateTags(operation, cipher);
        tags.Add("error.type", error.GetType().Name);
        Errors.Add(1, tags);
        activity?.SetStatus(ActivityStatusCode.Error, error.Message);
        activity?.SetTag("error.type", error.GetType().FullName);
    }

    private static TagList CreateTags(string operation, string cipher) =>
        new() { { "encryption.operation", operation }, { "encryption.cipher", cipher } };
}
