using System.Text.Json.Serialization;

namespace Larasharp.Framework.Testing.Runner.Timings;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TimingObservationFile))]
[JsonSerializable(typeof(TimingManifest))]
internal sealed partial class TimingJsonContext : JsonSerializerContext;
