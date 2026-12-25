using System.Text.Json.Serialization;

namespace Larasharp.Framework.Tenancy.Descriptions;

/// <summary>Reads a description that another version of the control tool wrote, with more or fewer fields.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    RespectNullableAnnotations = false,
    RespectRequiredConstructorParameters = false)]
[JsonSerializable(typeof(ApplicationDescription))]
internal sealed partial class StoredDescriptionJson : JsonSerializerContext;
