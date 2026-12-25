using System.Text.Json.Serialization;

namespace Larasharp.Framework.Tenancy.Tenants;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(NewTenantInput))]
internal sealed partial class NewTenantJson : JsonSerializerContext;
