using System.Text.Json.Serialization;

namespace Larasharp.Framework.Tenancy.Moves;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(MoveTenantInput))]
[JsonSerializable(typeof(DropCopyInput))]
internal sealed partial class MoveJson : JsonSerializerContext;
