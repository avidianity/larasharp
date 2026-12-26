using System.Text.Json.Serialization;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>The input of <c>cell:switch</c>, as <c>framework.operations</c> keeps it.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(SwitchCellInput))]
internal sealed partial class DeployInputJson : JsonSerializerContext;
