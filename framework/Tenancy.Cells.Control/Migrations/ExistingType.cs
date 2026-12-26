namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>A type of the checked database.</summary>
/// <param name="Schema">Its schema.</param>
/// <param name="Name">Its name.</param>
/// <param name="IsVisible">Whether its name without a schema means this type.</param>
/// <param name="Kind">What is known about it.</param>
internal sealed record ExistingType(string Schema, string Name, bool IsVisible, TypeKind Kind) : ExistingName(Schema, Name, IsVisible);
