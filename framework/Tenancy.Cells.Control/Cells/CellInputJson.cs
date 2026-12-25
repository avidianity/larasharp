using System.Text.Json.Serialization;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The inputs of the actions for cells, as <c>framework.operations</c> keeps them.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(CreateCellInput))]
[JsonSerializable(typeof(ChangeCellInput))]
internal sealed partial class CellInputJson : JsonSerializerContext;
