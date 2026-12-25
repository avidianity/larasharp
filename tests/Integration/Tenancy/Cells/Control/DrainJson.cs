using System.Text.Json.Serialization;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(DrainInput))]
internal sealed partial class DrainJson : JsonSerializerContext;
